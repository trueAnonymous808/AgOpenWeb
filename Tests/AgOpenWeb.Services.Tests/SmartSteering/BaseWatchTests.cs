// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // The field remembers the RTK base it was worked with, and another one is told once.
    public class BaseWatchTests
    {
        private const double Lat = 10.5, Lon = 20.5, Cm = 0.01 / 111195;   // one centimetre to the north (degrees)

        private static BaseWatch.Result Settle(BaseWatch w, double lat, string field, string kept)
        {
            BaseWatch.Result r = BaseWatch.Result.Nothing;
            for (int i = 0; i < BaseWatch.SettledReports; i++)
            {
                Assert.That(r, Is.EqualTo(BaseWatch.Result.Nothing), "too early");
                r = w.Report(lat, Lon, true, field, () => kept);
            }
            return r;
        }

        [Test]
        public void AFieldWithNoBaseKept_TakesTheOneInUse_WithoutAWord()
        {
            var w = new BaseWatch();
            Assert.That(Settle(w, Lat, "A", null), Is.EqualTo(BaseWatch.Result.Keep));
            Assert.That(w.Report(Lat, Lon, true, "A", () => null), Is.EqualTo(BaseWatch.Result.Nothing));

            var next = new BaseWatch();   // the next day
            Assert.That(Settle(next, Lat, "A", w.Line), Is.EqualTo(BaseWatch.Result.Nothing));
        }

        [TestCase(0.01, false)]
        [TestCase(0.08, true)]
        [TestCase(1.5, true)]
        [TestCase(25000, true)]
        public void AnotherBase_OrTheSameOneSurveyedAgain_IsToldOnce(double metres, bool told)
        {
            var before = new BaseWatch();
            Settle(before, Lat, "A", null);

            var w = new BaseWatch();
            BaseWatch.Result r = Settle(w, Lat + metres * 100 * Cm, "A", before.Line);
            Assert.That(r, Is.EqualTo(told ? BaseWatch.Result.Changed : BaseWatch.Result.Nothing));
            if (told) Assert.That(w.MovedM, Is.EqualTo(metres).Within(metres * 0.01 + 0.001));
            Assert.That(w.Report(Lat + metres * 100 * Cm, Lon, true, "A", () => null), Is.EqualTo(BaseWatch.Result.Nothing));
        }

        [Test]
        public void ChangedWhileWorking_IsToldToo_ButOnlyOnceTheFixIsBack()
        {
            var w = new BaseWatch();
            Settle(w, Lat, "A", null);
            for (int i = 0; i < 10; i++) Assert.That(w.Report(Lat + 1, Lon, false, "A", () => null), Is.EqualTo(BaseWatch.Result.Nothing));
            Assert.That(Settle(w, Lat + 1, "A", null), Is.EqualTo(BaseWatch.Result.Changed));
        }

        [Test]
        public void EachFieldHasItsOwn_AndNoFieldOrABrokenFileIsNoFault()
        {
            var w = new BaseWatch();
            Assert.That(w.Report(Lat, Lon, true, null, () => null), Is.EqualTo(BaseWatch.Result.Nothing));
            Assert.That(Settle(w, Lat, "A", "\0\0\0"), Is.EqualTo(BaseWatch.Result.Keep));
            Assert.That(w.Report(Lat, Lon, true, "B", () => (Lat + 1) + ";x"), Is.EqualTo(BaseWatch.Result.Keep));
            Assert.That(w.Report(double.NaN, Lon, true, "B", () => null), Is.EqualTo(BaseWatch.Result.Nothing));
        }
    }
}
