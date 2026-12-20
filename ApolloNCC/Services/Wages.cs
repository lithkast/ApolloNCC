using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ApolloNCC.Api;
using ApolloNCC.Remote;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace ApolloNCC.Services;

/// <summary>Gil this PC has traded someone for a night's work, so a second press only pays what is left.</summary>
[Serializable]
public sealed class WagePayment
{
    public string RowId { get; set; } = "";
    public long Gil { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// The Pay button: trades whoever the player is targeting the gil a roster row is owed tonight. The target may be an
/// alt, so the name isn't compared; the player sees it in the trade window before agreeing to anything.
/// </summary>
public sealed class Wages(Configuration config, ApolloState state)
{
    private static readonly TimeSpan Night = TimeSpan.FromHours(16);

    private readonly PayTrade trade = new(new GameTrade());
    private int working;
    private string shown = "";

    public bool Busy => this.trade.Busy || this.working > 0;

    /// <summary>How the last press went, or is going.</summary>
    public string Status { get; private set; } = "";

    public bool Failed { get; private set; }

    /// <summary>Owners and co-owners pay people, but not themselves, the administrator or Calypso.</summary>
    public bool CanPay(HrRow row) =>
        state.Access?.IsOwner == true && row.Id != state.MyRow?.Id && row.Id != state.Config.AdminRoster &&
        !row.Name.Split(' ')[0].Equals("Calypso", StringComparison.OrdinalIgnoreCase);

    public long PaidTonight(HrRow row, DateTimeOffset now) =>
        config.WagePayments.Where(p => p.RowId == row.Id && now - p.At < Night).Sum(p => p.Gil);

    /// <summary>Gil still owed for tonight. Null when there is no figure to pay.</summary>
    public long? Owed(HrRow row, DateTimeOffset now)
    {
        var total = state.SummaryFor(row, now).Total;
        return double.IsFinite(total) ? Math.Max(0, (long)Math.Round(total) - this.PaidTonight(row, now)) : null;
    }

    /// <summary>For the button in the game's window.</summary>
    public void Press(HrRow row) => Task.Run(() => this.PayAsync(row.Id));

    /// <summary>Works out what is owed from fresh figures, then opens the trade. Also what the phone's button does.</summary>
    public async Task<RemoteReply> PayAsync(string rowId)
    {
        if (Interlocked.Exchange(ref this.working, 1) == 1)
            return new RemoteReply(false, "Still working on the last press.");
        RemoteReply reply;
        try
        {
            reply = state.Access?.IsOwner != true
                ? new RemoteReply(false, "Only owners and co-owners can pay staff.")
                : await this.StartAsync(rowId).ConfigureAwait(false);
        }
        catch (ApolloException e)
        {
            reply = new RemoteReply(false, e.Message);
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Could not start a pay trade");
            reply = new RemoteReply(false, "The trade could not be opened. See /xllog for details.");
        }
        finally
        {
            this.working = 0;
        }

        (this.Status, this.Failed) = (reply.Message, !reply.Ok);
        return reply;
    }

    /// <summary>Called every frame on the framework thread.</summary>
    public void Tick(DateTimeOffset now)
    {
        this.trade.Tick(now);
        if (this.trade.Status == this.shown)
            return;
        this.shown = this.trade.Status;
        (this.Status, this.Failed) = (this.trade.Status, this.trade.Failed);
        Alerts.Say(this.Status, this.Failed);
    }

    private async Task<RemoteReply> StartAsync(string rowId)
    {
        await state.RefreshPayAsync().ConfigureAwait(false);
        return await Plugin.Framework.RunOnFrameworkThread(() => this.Start(rowId, DateTimeOffset.UtcNow)).ConfigureAwait(false);
    }

    private RemoteReply Start(string rowId, DateTimeOffset now)
    {
        static RemoteReply No(string why) => new(false, why);

        if (state.Roster.FirstOrDefault(r => r.Id == rowId) is not { } row)
            return No("They aren't on the roster any more.");
        if (!this.CanPay(row))
            return No($"{row.Name} isn't paid with this button.");
        if (row.Paid)
            return No($"{row.Name} is already marked paid on the HR page.");
        if (this.Owed(row, now) is not { } owed)
            return No($"{row.Name} has no set pay to trade.");
        if (owed < 1)
            return No(this.PaidTonight(row, now) > 0 ? $"{row.Name} has been paid everything so far tonight." : $"{row.Name} isn't owed anything tonight.");
        if (Plugin.TargetManager.Target is not IPlayerCharacter target || target.EntityId == Plugin.ObjectTable.LocalPlayer?.EntityId)
            return No($"Target {row.Name} in the game first.");

        var who = target.Name.TextValue;
        var problem = this.trade.Start(target.EntityId, who, owed, now, gil => this.Record(row.Id, gil));
        if (problem.Length > 0)
            return No(problem);
        this.shown = this.trade.Status;
        return new RemoteReply(true, $"Asked {who} to trade for {row.Name}'s {Venue.Gil(owed)}. Check the trade in the game and press Trade.");
    }

    private void Record(string rowId, long gil)
    {
        var now = DateTimeOffset.UtcNow;
        config.WagePayments.RemoveAll(p => now - p.At >= Night);
        config.WagePayments.Add(new WagePayment { RowId = rowId, Gil = gil, At = now });
        config.Save();
    }

    private sealed unsafe class GameTrade : ITradeWindow
    {
        public TradeStep Step => (TradeStep)(int)InventoryManager.Instance()->TradeLocalState;

        public bool Settling => InventoryManager.Instance()->TradeIsSyncPending;

        public uint Partner => InventoryManager.Instance()->TradePartnerEntityId;

        public long Gil => InventoryManager.Instance()->GetGil();

        public void Ask(uint entityId) => InventoryManager.Instance()->SendTradeRequest(entityId);

        public void PutIn(uint gil) => InventoryManager.Instance()->SetTradeGilAmount(gil);
    }
}
