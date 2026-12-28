// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune;

/// <summary>The roll zero out of the U-turns: the ground's slope goes round with the heading, an error of the zero does not.</summary>
[TestFixture]
public class RollZeroOfTurnsTests
{
    // a tractor that goes up and down a sloping field; every fix is handed on with the roll its sensor shows
    private sealed class Drive
    {
        public double SlopeE = 2, SlopeN = -1, ZeroError, PullDeg, Rough, SpeedMs = 2.5, RadiusM = 5;
        public Action<double, double, double, double, double> Fix = (_, _, _, _, _) => { };   // t, east, north, speed, roll
        private readonly Random _r;
        private double _t, _e, _n, _h, _lean;
        public Drive(int seed) => _r = new Random(seed);

        public void Go(double metres, double curvature)
        {
            for (double s = 0; s < metres; s += SpeedMs * 0.1)
            {
                _t += 0.1;
                _h += curvature * SpeedMs * 0.1;
                _e += Math.Sin(_h) * SpeedMs * 0.1;
                _n += Math.Cos(_h) * SpeedMs * 0.1;
                _lean += -_lean * 0.02 + (_r.NextDouble() - 0.5) * Rough;
                double pull = SpeedMs * SpeedMs * curvature;   // m/s² to the right
                Fix(_t, _e, _n, SpeedMs, SlopeE * Math.Cos(_h) - SlopeN * Math.Sin(_h) + ZeroError + PullDeg * pull + _lean);
            }
        }

        public void PassAndTurn(bool right, double passM = 60)
        {
            Go(passM, 0);
            Go(Math.PI * RadiusM, (right ? 1 : -1) / RadiusM);
        }
    }

    private static RollZeroOfTurns After(Drive d, int turns, Func<int, bool> right)
    {
        var tune = new RollZeroOfTurns();
        d.Fix = (t, e, n, v, roll) => tune.AddSample(t, e, n, v, roll, true);
        for (int i = 0; i < turns; i++) d.PassAndTurn(right(i));
        d.Go(60, 0);
        return tune;
    }

    [TestCase(0)]
    [TestCase(1.3)]
    [TestCase(-0.7)]
    public void OneTurnTellsTheZeroFromTheSlope(double error)
    {
        // (the pull as it is reckoned with: then one turn says it exactly)
        var tune = After(new Drive(1) { ZeroError = error, PullDeg = RollZeroOfTurns.LeanPerPullDeg }, 1, _ => true);
        Assert.That(tune.Turns, Is.EqualTo(1));
        Assert.That(tune.Estimate(out double e, out double unsure), Is.True);
        Assert.That(e, Is.EqualTo(error).Within(0.1));
        Assert.That(unsure, Is.GreaterThan(0.5), "one turn alone is not to be relied on");
    }

    [TestCase(0)]
    [TestCase(-6)]
    public void ASensorThatFeelsThePullOtherwiseIsFoundOutByTurningBothWays(double pull)
    {
        var tune = After(new Drive(2) { ZeroError = 0.5, PullDeg = pull }, 8, i => i % 2 == 0);
        tune.Estimate(out double e, out _);
        Assert.That(e, Is.EqualTo(0.5).Within(0.1));
        // more turns to the one side than to the other
        tune = After(new Drive(2) { ZeroError = 0.5, PullDeg = pull }, 12, i => i % 4 != 0);
        tune.Estimate(out e, out _);
        Assert.That(e, Is.EqualTo(0.5).Within(0.15));
    }

    [Test]
    public void OnUnevenGroundTheTurnsAreAsFarOffAsTheySay()
    {
        double sq = 0, says = 0;
        for (int seed = 1; seed <= 30; seed++)
        {
            var tune = After(new Drive(seed) { ZeroError = 0.8, PullDeg = -2, Rough = 0.5 }, 16, i => i % 2 == 0);
            tune.Estimate(out double e, out double unsure);
            sq += (e - 0.8) * (e - 0.8) / 30;
            says += unsure / 30;
        }
        Assert.That(Math.Sqrt(sq), Is.LessThan(1.3 * says));
        Assert.That(says, Is.LessThan(0.3));
    }

    [Test]
    public void WhatIsNoUTurnSaysNothing()
    {
        var d = new Drive(3) { ZeroError = 1 };
        var tune = new RollZeroOfTurns();
        d.Fix = (t, e, n, v, roll) => tune.AddSample(t, e, n, v, roll, true);
        d.Go(200, 0);
        d.Go(8, 1.0 / 5);                 // a corner of 90 degrees
        d.Go(100, 0);
        d.Go(20 * Math.PI, 1.0 / 5);      // twice round on the spot
        d.Go(100, 0);
        d.Go(Math.PI * 60, 1.0 / 60);     // a wide bend right round
        d.Go(100, 0);
        Assert.That(tune.Turns, Is.Zero);
        Assert.That(tune.Estimate(out double none, out double unsure), Is.False);
        Assert.That((none, unsure), Is.EqualTo((0.0, double.PositiveInfinity)));
    }

    [Test]
    public void ATurnWithBackingUpDoesNotCount_AndNoRollEither()
    {
        var d = new Drive(4) { ZeroError = 1 };
        var tune = new RollZeroOfTurns();
        bool forward = true;
        d.Fix = (t, e, n, v, roll) => tune.AddSample(t, e, n, v, roll, forward);
        d.Go(60, 0);
        d.Go(8, 1.0 / 5);
        forward = false;
        d.Go(4, 0);
        forward = true;
        d.Go(8, 1.0 / 5);
        d.Go(60, 0);
        Assert.That(tune.Turns, Is.Zero);
        d.Fix = (t, e, n, v, _) => tune.AddSample(t, e, n, v, 88888, true);   // no IMU
        d.PassAndTurn(true);
        d.Go(60, 0);
        Assert.That(tune.Turns, Is.Zero);
    }

    [Test]
    public void ATurnThroughADitchDoesNotCarryTheRestAway()
    {
        var d = new Drive(5) { ZeroError = 0.2, PullDeg = -3 };
        var tune = After(d, 8, i => i % 2 == 0);
        d.ZeroError = 14;
        d.PassAndTurn(true);
        d.Go(60, 0);
        Assert.That(tune.Turns, Is.EqualTo(9));
        tune.Estimate(out double e, out _);
        Assert.That(e, Is.EqualTo(0.2).Within(0.45));
    }

    [Test]
    public void AChangedZeroIsCountedOver()
    {
        var tune = After(new Drive(6) { ZeroError = 0.9, PullDeg = -3 }, 4, i => i % 2 == 0);
        tune.ZeroMoved(0.6);
        tune.Estimate(out double e, out _);
        Assert.That(e, Is.EqualTo(0.3).Within(0.05));
    }

    // ---- with the passes, in the tuner of the roll zero ----

    // up and down a field of so many passes, on the line all along; AddWay gets everything, AddSample the passes
    private static void Field(RollZeroTune tune, double zeroError, int passes, int seed, bool turns, double rough = 0.5)
    {
        var d = new Drive(seed) { ZeroError = zeroError, PullDeg = -3, Rough = rough };
        bool onLine = false;
        d.Fix = (t, e, n, v, roll) =>
        {
            tune.AddSample(e, n, 0, roll, onLine);
            if (turns) tune.AddWay(t, e, n, v, roll, true);
        };
        for (int i = 0; i < passes; i++)
        {
            onLine = true;
            d.Go(200, 0);
            onLine = false;
            d.Go(Math.PI * d.RadiusM, (i % 2 == 0 ? 1 : -1) / d.RadiusM);
        }
    }

    [Test]
    public void TheTurnsBringTheZeroNearer()
    {
        double Left(bool turns)
        {
            double sq = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                var tune = new RollZeroTune();
                tune.ZeroIs(0);
                Field(tune, 0.65, 16, seed, turns);
                tune.Recommend(0, out double zero);
                sq += (zero - 0.65) * (zero - 0.65) / 40;
            }
            return Math.Sqrt(sq);
        }
        double without = Left(false), with = Left(true);
        TestContext.Out.WriteLine($"left of 0.65 degrees after 3.2 km: {without:0.00} by the passes, {with:0.00} with the turns");
        Assert.That(with, Is.LessThan(0.9 * without));
    }

    [Test]
    public void WhatWasSureYesterdayIsTrustedToday()
    {
        var first = new RollZeroTune();
        first.ZeroIs(0.4);
        Assert.That(first.Sure, Is.False);
        Field(first, 0, 40, 1, true, 0.2);
        Assert.That(first.Recommend(0.4, out _), Is.EqualTo(TuneVerdict.Good));
        Assert.That(first.Sure, Is.True);

        int Moved(double? learnt)
        {
            int moved = 0;
            for (int seed = 1; seed <= 40; seed++)
            {
                var tune = new RollZeroTune { LearntZero = learnt };
                tune.ZeroIs(0.4);
                Field(tune, 0, 6, seed, true, 1.5);
                if (tune.Recommend(0.4, out _) == TuneVerdict.RollZeroOff) moved++;
            }
            return moved;
        }
        int unknown = Moved(null), known = Moved(0.4), another = Moved(0.1);
        Assert.That(known, Is.LessThan(unknown), "a right zero is left alone more often");
        Assert.That(another, Is.EqualTo(unknown), "somebody set another one since: nothing is known of that");
    }

    [Test]
    public void AnotherFieldKeepsWhatIsKnownOfTheSensor()
    {
        var tune = new RollZeroTune();
        tune.ZeroIs(0);
        Field(tune, 1.2, 20, 3, true);
        Assert.That(tune.Recommend(0, out double before), Is.EqualTo(TuneVerdict.RollZeroOff));
        tune.OtherField();
        Assert.That(tune.Recommend(0, out double after), Is.EqualTo(TuneVerdict.RollZeroOff));
        Assert.That(after, Is.EqualTo(before).Within(0.05));
        tune.Reset();   // (another tractor)
        Assert.That(tune.Recommend(0, out _), Is.EqualTo(TuneVerdict.Collecting));
    }
}
