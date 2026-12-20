using System;

namespace ApolloNCC.Services;

/// <summary>How far the game says a trade has got. The same numbers as the game's own.</summary>
public enum TradeStep
{
    None = 1,
    Asked = 2,
    Choosing = 3,
    LockedIn = 4,
    Confirming = 5,
    Confirmed = 6,
}

/// <summary>The game's trade window. Kept apart so paying can be tested without the game.</summary>
public interface ITradeWindow
{
    TradeStep Step { get; }

    /// <summary>The window is still catching up with the game's server.</summary>
    bool Settling { get; }

    /// <summary>Who the open trade is with.</summary>
    uint Partner { get; }

    /// <summary>The gil this character is carrying.</summary>
    long Gil { get; }

    void Ask(uint entityId);

    void PutIn(uint gil);
}

/// <summary>
/// Pays one person by trading: asks them to trade, puts the gil in, and waits. It never presses Trade or the
/// confirmation, so gil only leaves once the player has seen the name and the amount and agreed in the game. One trade
/// holds a million at most, so a larger sum asks again after each trade, and stops as soon as one doesn't go through.
/// </summary>
public sealed class PayTrade(ITradeWindow game)
{
    /// <summary>The most gil the game lets one trade hold.</summary>
    public const long MostPerTrade = 1_000_000;

    private static readonly TimeSpan AskGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WindowGrace = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BetweenTrades = TimeSpan.FromSeconds(1.5);

    private enum Phase
    {
        Idle,
        Asking,
        Opened,
        Filled,
        Closing,
        Waiting,
    }

    private Phase phase = Phase.Idle;
    private DateTimeOffset since;
    private bool answered;
    private uint entityId;
    private string name = "";
    private long left;
    private long carried;
    private Action<long> paid = _ => { };

    public bool Busy => this.phase != Phase.Idle;

    /// <summary>What is happening, or how it ended, worded for the player.</summary>
    public string Status { get; private set; } = "";

    /// <summary>It stopped before everything was paid.</summary>
    public bool Failed { get; private set; }

    /// <param name="onPaid">Told how much gil changed hands after each trade.</param>
    /// <returns>Why it can't start, or an empty string.</returns>
    public string Start(uint entityId, string name, long gil, DateTimeOffset now, Action<long> onPaid)
    {
        if (this.Busy || game.Step > TradeStep.None)
            return "Finish or close the trade that's open first.";
        if (gil < 1)
            return "There is nothing to pay.";
        if (game.Gil < gil)
            return $"You're carrying {Text(game.Gil)} gil, and they are owed {Text(gil)}.";

        (this.entityId, this.name, this.left, this.paid) = (entityId, name, gil, onPaid);
        this.Failed = false;
        this.Ask(now);
        return "";
    }

    /// <summary>Called every frame on the framework thread.</summary>
    public void Tick(DateTimeOffset now)
    {
        var step = game.Step;
        var open = step > TradeStep.None;
        switch (this.phase)
        {
            case Phase.Asking when step >= TradeStep.Choosing:
                this.Go(Phase.Opened, now);
                break;
            case Phase.Asking when open:
                this.answered = true;
                break;
            case Phase.Asking when this.answered:
                this.Stop($"{this.name} didn't take the trade.");
                break;
            case Phase.Asking when now - this.since > AskGrace:
                this.Stop($"The game didn't offer {this.name} a trade. Stand next to them and try again.");
                break;

            case Phase.Opened when !open:
                this.Stop("The trade closed before the gil went in.");
                break;
            case Phase.Opened when game.Partner != this.entityId:
                this.Stop($"That trade isn't with {this.name}, so no gil was put in.");
                break;
            case Phase.Opened when now - this.since >= WindowGrace && !game.Settling:
                this.carried = game.Gil;
                var now1 = Math.Min(this.left, MostPerTrade);
                game.PutIn((uint)now1);
                this.Status = $"Check that the trade with {this.name} shows {Text(now1)} gil, then press Trade.";
                this.Go(Phase.Filled, now);
                break;

            case Phase.Filled when !open:
                this.Go(Phase.Closing, now);
                break;

            // the gil goes a moment after the window closes
            case Phase.Closing when game.Gil < this.carried:
                this.Count(this.carried - game.Gil, now);
                break;
            case Phase.Closing when now - this.since > Settle:
                this.Stop("The trade closed and no gil changed hands.");
                break;

            case Phase.Waiting when now - this.since >= BetweenTrades:
                if (open)
                    this.Stop($"Another trade opened. {Text(this.left)} gil is still owed to {this.name}.");
                else
                    this.Ask(now);
                break;
        }
    }

    private static string Text(long gil) => gil.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private void Ask(DateTimeOffset now)
    {
        this.answered = false;
        this.Status = $"Asking {this.name} to trade: {Text(Math.Min(this.left, MostPerTrade))} gil" +
                      (this.left > MostPerTrade ? $" of {Text(this.left)}." : ".");
        this.Go(Phase.Asking, now);
        game.Ask(this.entityId);
    }

    private void Count(long gil, DateTimeOffset now)
    {
        this.paid(gil);
        this.left -= gil;
        if (this.left < 1)
        {
            this.Status = $"Paid {this.name} in full.";
            this.phase = Phase.Idle;
        }
        else
        {
            this.Status = $"{Text(gil)} gil paid. {Text(this.left)} to go.";
            this.Go(Phase.Waiting, now);
        }
    }

    private void Go(Phase next, DateTimeOffset now) => (this.phase, this.since) = (next, now);

    private void Stop(string why)
    {
        this.Status = why;
        this.Failed = true;
        this.phase = Phase.Idle;
    }
}
