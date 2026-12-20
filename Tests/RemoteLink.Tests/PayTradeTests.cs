using System;
using System.Collections.Generic;
using System.Linq;
using ApolloNCC.Services;
using Xunit;

public sealed class FakeTrade : ITradeWindow
{
    public TradeStep Step { get; set; } = TradeStep.None;
    public bool Settling { get; set; }
    public uint Partner { get; set; }
    public long Gil { get; set; } = 10_000_000;
    public int Asked;
    public readonly List<uint> In = [];

    public void Ask(uint entityId) => this.Asked++;

    public void PutIn(uint gil) => this.In.Add(gil);
}

public sealed class PayTradeTests
{
    private readonly FakeTrade game = new();
    private readonly PayTrade pay;
    private readonly List<long> paid = [];
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;

    public PayTradeTests() => this.pay = new PayTrade(this.game);

    private string Start(long gil) => this.pay.Start(7, "Test Alt", gil, this.now, this.paid.Add);

    private void Run(double seconds)
    {
        for (var t = 0d; t < seconds; t += 0.1)
        {
            this.now += TimeSpan.FromSeconds(0.1);
            this.pay.Tick(this.now);
        }
    }

    private void Open(uint partner = 7)
    {
        this.game.Step = TradeStep.Asked;
        this.Run(1);
        (this.game.Partner, this.game.Step) = (partner, TradeStep.Choosing);
        this.Run(1);
    }

    private void Agree()
    {
        this.game.Step = TradeStep.Confirmed;
        this.Run(1);
        this.game.Step = TradeStep.None;
        this.Run(0.3);
        this.game.Gil -= this.game.In.Last();
        this.Run(0.3);
    }

    [Fact]
    public void PaysASmallSumInOneTrade()
    {
        Assert.Equal("", this.Start(420_000));
        this.Open();
        Assert.Equal([420_000u], this.game.In);
        Assert.Empty(this.paid);
        this.Agree();
        Assert.Equal([420_000L], this.paid);
        Assert.False(this.pay.Busy);
        Assert.False(this.pay.Failed);
        this.Run(10);
        Assert.Equal(1, this.game.Asked);
    }

    [Fact]
    public void SplitsMoreThanAMillion()
    {
        this.Start(2_250_000);
        for (var i = 0; i < 3; i++)
        {
            this.Open();
            this.Agree();
            this.Run(2);
        }

        Assert.Equal([1_000_000u, 1_000_000u, 250_000u], this.game.In);
        Assert.Equal(2_250_000, this.paid.Sum());
        Assert.Equal(3, this.game.Asked);
        Assert.False(this.pay.Busy);
    }

    [Fact]
    public void CancellingStopsTheRest()
    {
        this.Start(2_000_000);
        this.Open();
        this.Agree();
        this.Run(2);
        this.Open();
        this.game.Step = TradeStep.None;
        this.Run(8);
        Assert.Equal([1_000_000L], this.paid);
        Assert.True(this.pay.Failed);
        Assert.Equal(2, this.game.Asked);
    }

    [Fact]
    public void CountsWhatWasReallyTraded()
    {
        this.Start(500_000);
        this.Open();
        this.game.Step = TradeStep.None;
        this.game.Gil -= 300_000;
        this.Run(3);
        Assert.Equal([300_000L], this.paid);
        Assert.Equal(2, this.game.Asked);
    }

    [Fact]
    public void NeverPaysSomeoneElse()
    {
        this.Start(500_000);
        this.Open(partner: 8);
        Assert.Empty(this.game.In);
        Assert.True(this.pay.Failed);
    }

    [Fact]
    public void GivesUpWhenNobodyTakesIt()
    {
        this.Start(500_000);
        this.Run(6);
        Assert.Contains("Stand next to them", this.pay.Status);

        this.Start(500_000);
        this.game.Step = TradeStep.Asked;
        this.Run(30);
        Assert.True(this.pay.Busy);
        this.game.Step = TradeStep.None;
        this.Run(0.2);
        Assert.Contains("didn't take", this.pay.Status);
        Assert.Empty(this.game.In);
    }

    [Fact]
    public void RefusesWithoutEnoughGilOrWithATradeOpen()
    {
        this.game.Gil = 100;
        Assert.Contains("carrying 100", this.Start(500));
        this.game.Gil = 1000;
        this.game.Step = TradeStep.Choosing;
        Assert.Contains("close the trade", this.Start(500));
        Assert.Equal(0, this.game.Asked);
    }
}
