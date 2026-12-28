// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Profile;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A new vehicle starts with the method chosen by the program. A vehicle that was here before keeps the method it was steered
/// with, and one from AgOpenGPS the method set there.
/// </summary>
[TestFixture]
public class SteerMethodOfAProfileTests
{
    private string _dir = null!;

    private sealed class Vehicles : VehicleProfileService
    {
        public Vehicles(string dir) : base(NullLogger<VehicleProfileService>.Instance, dir) { }
    }

    [SetUp]
    public void SetUp() => _dir = Directory.CreateTempSubdirectory("aow-method").FullName;

    [TearDown]
    public void TearDown() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Test]
    public void A_new_vehicle_starts_on_automatic_and_keeps_it()
    {
        var service = new Vehicles(_dir);
        service.CreateDefaultProfile("New", new ConfigurationStore());
        var store = new ConfigurationStore();
        Assert.That(service.Load("New", store), Is.True);
        Assert.That(store.SmartSteering.Method, Is.EqualTo(SteerMethod.Auto));
    }

    /// <summary>A new vehicle's figures are the program's guess: it tunes itself from the first pass on. The rest stays off.</summary>
    [Test]
    public void A_new_vehicle_tunes_itself_and_keeps_it()
    {
        var service = new Vehicles(_dir);
        var was = new ConfigurationStore();
        was.SmartSteering.FieldLearning = true;
        service.CreateDefaultProfile("New", was);
        var store = new ConfigurationStore();
        Assert.That(service.Load("New", store), Is.True);
        Assert.That(store.SmartSteering.AutoTune, Is.True);
        Assert.That(store.SmartSteering.TuneBaseline, Is.Empty, "taken at the first fix, from what the vehicle then has");
        Assert.That(store.SmartSteering.FieldLearning, Is.False);
    }

    [Test]
    public void A_vehicle_of_before_keeps_its_tuning_switch([Values] bool on)
    {
        var service = new Vehicles(_dir);
        var was = new ConfigurationStore();
        was.SmartSteering.AutoTune = on;
        service.Save("Old", was);
        var store = new ConfigurationStore();
        store.SmartSteering.AutoTune = !on;   // (another vehicle was in use)
        service.Load("Old", store);
        Assert.That(store.SmartSteering.AutoTune, Is.EqualTo(on));
    }

    /// <summary>An AgOpenGPS vehicle was set up by somebody: its values are left alone, whatever vehicle was in use before.</summary>
    [Test]
    public void An_AgOpenGPS_vehicle_does_not_take_over_the_switches_of_the_vehicle_in_use()
    {
        var store = new ConfigurationStore();
        store.SmartSteering.AutoTune = store.SmartSteering.FieldLearning = true;
        store.SmartSteering.TuneBaseline = "of the other vehicle";
        AgOpenWeb.Services.Profile.AgOpenGpsSettings.ApplyToStore(new Dictionary<string, string>(), "Imported", "Imported.xml", store);
        Assert.That(store.SmartSteering.AutoTune, Is.False);
        Assert.That(store.SmartSteering.FieldLearning, Is.False);
        Assert.That(store.SmartSteering.TuneBaseline, Is.Empty);
    }

    [Test]
    public void A_vehicle_of_before_keeps_its_method([Values] SteerMethod method)
    {
        var service = new Vehicles(_dir);
        var was = new ConfigurationStore();
        was.SmartSteering.Method = method;
        service.Save("Old", was);
        var store = new ConfigurationStore();
        store.SmartSteering.Method = SteerMethod.Auto;   // (another vehicle was in use)
        service.Load("Old", store);
        Assert.That(store.SmartSteering.Method, Is.EqualTo(method));
    }

    [Test]
    public void A_file_from_before_the_methods_stays_on_the_steering_it_had()
    {
        var service = new Vehicles(_dir);
        service.Save("Older", new ConfigurationStore());
        string path = Path.Combine(_dir, "Older.json");
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.That(root.Remove("smartSteering"), Is.True);
        File.WriteAllText(path, root.ToJsonString());
        var store = new ConfigurationStore();
        store.SmartSteering.Method = SteerMethod.Auto;
        Assert.That(service.Load("Older", store), Is.True);
        Assert.That(store.SmartSteering.Method, Is.EqualTo(SteerMethod.PurePursuit));
    }

    [TestCase("setVehicle_isMpcUsed", SteerMethod.Mpc)]
    [TestCase("setVehicle_isLqrUsed", SteerMethod.Lqr)]
    [TestCase("setVehicle_isHybridUsed", SteerMethod.Hybrid)]
    [TestCase("setVehicle_isStanleyUsed", SteerMethod.PurePursuit)]
    public void One_from_AgOpenGPS_keeps_what_was_set_there(string setting, SteerMethod method)
    {
        var store = new ConfigurationStore();
        store.SmartSteering.Method = SteerMethod.Auto;
        AgOpenGpsSettings.ApplyToStore(new Dictionary<string, string> { [setting] = "True" }, "From", "From.xml", store);
        Assert.Multiple(() =>
        {
            Assert.That(store.SmartSteering.Method, Is.EqualTo(method));
            Assert.That(store.Guidance.IsPurePursuit, Is.EqualTo(setting != "setVehicle_isStanleyUsed"));
        });
    }
}
