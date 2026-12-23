// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // A point of a new line set without a steady RTK fix is told at once; who works without RTK hears nothing.
    public class WeakPointTests
    {
        private IGpsPipelineService _pipeline = null!;
        private INtripClientService _ntrip = null!;
        private WorkWatchService _watch = null!;
        private readonly List<string> _told = new();
        private double _t;

        [SetUp]
        public void SetUp()
        {
            _pipeline = Substitute.For<IGpsPipelineService>();
            _ntrip = Substitute.For<INtripClientService>();
            var timers = Substitute.For<IUiTimerFactory>();
            _watch = new WorkWatchService(new ConfigurationStore(), _pipeline, _ntrip, timers, NullLogger<WorkWatchService>.Instance);
            _told.Clear();
            _watch.Told += _told.Add;
            _watch.Start();
        }

        private int Point(bool fixedRtk, bool good, bool simulator = false)
        {
            _pipeline.CycleCompleted += Raise.Event<Action<GpsCycleResult>>(new GpsCycleResult
            {
                Steer = new SteerSample { T = _t += 0.1, RtkFixed = fixedRtk, GoodData = good, Simulator = simulator },
            });
            _watch.Drain();
            int before = _told.Count;
            _watch.LinePointSet();
            return _told.Count - before;
        }

        [Test]
        public void Told_when_the_fix_seen_before_is_away_and_not_with_it()
        {
            Assert.That(Point(fixedRtk: true, good: true), Is.Zero);
            Assert.That(Point(fixedRtk: false, good: false), Is.EqualTo(1));
            Assert.That(_told[0], Does.Contain("the point set now can be far off"));
            Assert.That(Point(fixedRtk: true, good: true), Is.Zero);
        }

        [Test]
        public void Who_never_had_RTK_hears_nothing_unless_corrections_are_asked_for()
        {
            Assert.That(Point(fixedRtk: false, good: false), Is.Zero);
            _ntrip.IsActive.Returns(true);
            Assert.That(Point(fixedRtk: false, good: false), Is.EqualTo(1));
        }

        [Test]
        public void The_simulator_hears_nothing()
        {
            Point(fixedRtk: true, good: true);
            Point(fixedRtk: false, good: false);
            Assert.That(Point(fixedRtk: false, good: false, simulator: true), Is.Zero);
        }
    }
}
