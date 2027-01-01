// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using AgOpenWeb.ViewModels.Wizards.SteerWizard;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A web command is held to the settings' rules by the backend, whatever page sends it (#1098): a
/// remixed or third-party page can send anything. <c>config.set</c> and the steer wizard's fields
/// refuse a value no setting takes, the setting keeps its value, and the sender is told why.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class SettingRefusalCommandTests
{
    private ConfigurationStore _store = null!;
    private IConfigurationService _cfg = null!;

    [SetUp]
    public void SetUp()
    {
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
        _cfg = Substitute.For<IConfigurationService>();
        _cfg.Store.Returns(_store);
    }

    private string? ConfigSet(string key, string value) => RemoteServerWiring.ApplyCheckedConfigSet(_store, _cfg, key, value);

    // An articulated tractor's distances are from its joint, half a wheelbase ahead of the rear axle: the hitch stays where it is.
    [Test]
    public void Another_vehicle_type_keeps_the_hitch_where_it_is()
    {
        _store.Vehicle.Wheelbase = 3.6;
        _store.Vehicle.HitchLength = 1.1;
        ConfigSet("vehicle.type", "2");
        Assert.That(_store.Vehicle.HitchLength, Is.EqualTo(2.9).Within(1e-9));
        ConfigSet("vehicle.type", "0");
        Assert.That(_store.Vehicle.HitchLength, Is.EqualTo(1.1).Within(1e-9));
    }

    public static IEnumerable<TestCaseData> EveryKeyAndBadValue()
    {
        foreach (var rule in SettingRules.Rules.Where(r => r.Key != null))
        {
            string prefix = rule.Key == "tool.sectionWidth" ? "0," : "";
            var bad = new List<string> { "NaN", "Infinity", "-Infinity" };
            if (double.IsFinite(rule.Min)) bad.Add(Sent(rule, rule.Min - Math.Max(1, Math.Abs(rule.Min) * 0.1)));
            if (double.IsFinite(rule.Max)) bad.Add(Sent(rule, rule.Max + Math.Max(1, Math.Abs(rule.Max) * 0.1)));
            if (rule.Choices != null || rule.OneOf != null) bad.Add("-77");
            foreach (var v in bad)
                yield return new TestCaseData(rule.Key, prefix + v).SetName($"config.set {rule.Key} refuses {v}");
        }
    }

    // The value as config.set sends it (U-turn compensation in percent).
    private static string Sent(SettingRule rule, double stored) =>
        (rule.Unit == SettingUnit.ChangePercent ? GuidanceConfig.UTurnCompensationToPercent(stored) : stored)
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    [TestCaseSource(nameof(EveryKeyAndBadValue))]
    public void Config_set_refuses_a_bad_value_and_keeps_the_one_before(string key, string value)
    {
        var rule = SettingRules.ByKey(key)!;
        string before = Snapshot();

        string? why = ConfigSet(key, value);

        Assert.That(why, Is.Not.Null.And.Not.Empty, "the sender is told why");
        Assert.That(Snapshot(), Is.EqualTo(before), rule.Path + " kept its value");
    }

    // The automatic tuning trusts a roll zero measured by turning round more than one set any other way.
    [TestCase("roll.rollZero", "1.5", false)]
    [TestCase("roll.rollZero", "0.62", true)]   // (the value that is there, sent again)
    [TestCase("roll.setZero", "1", false)]
    [TestCase("roll.isRollInvert", "1", false)]
    [TestCase("roll.rollFilter", "0.2", true)]
    [TestCase("roll.turnedZero", "NaN", true)]
    [TestCase("roll.turnedZero", "45", true)]
    public void A_roll_zero_measured_by_turning_round_is_known_until_another_is_set(string key, string value, bool still)
    {
        Assert.That(ConfigSet("roll.turnedZero", "0.4"), Is.Null);
        Assert.That((_store.Ahrs.RollZero, _store.Ahrs.RollZeroTurned), Is.EqualTo((0.4, (double?)0.4)));
        _store.Ahrs.RollZero = 0.62;            // the tuning moves it on
        ConfigSet(key, value);
        Assert.That(_store.Ahrs.RollZeroTurned, Is.EqualTo(still ? 0.4 : (double?)null));
    }

    // The parser turns the roll round first and takes the zero off after it: with the old sign level ground read twice the zero.
    [Test]
    public void Inverting_the_roll_takes_its_zero_along_so_level_ground_still_reads_zero()
    {
        const double sensorOnLevelGround = 1.5;   // mounted askew
        double Reads() => (_store.Ahrs.IsRollInvert ? -sensorOnLevelGround : sensorOnLevelGround) - _store.Ahrs.RollZero;
        _store.Ahrs.RollZero = 1.5;
        _store.SmartSteering.TuneBaseline = AgOpenWeb.Services.SmartSteering.AutoTune.SteerBaseline.From(_store).Save();
        double StartingZero() => AgOpenWeb.Services.SmartSteering.AutoTune.SteerBaseline.Load(_store.SmartSteering.TuneBaseline)!.RollZero;

        foreach (var (sent, zero) in new[] { ("0", 1.5), ("1", -1.5), ("1", -1.5), ("0", 1.5) })
        {
            Assert.That(ConfigSet("roll.isRollInvert", sent), Is.Null);
            Assert.That((_store.Ahrs.IsRollInvert, _store.Ahrs.RollZero), Is.EqualTo((sent == "1", zero)));
            Assert.That(Reads(), Is.Zero);
            Assert.That(StartingZero(), Is.EqualTo(zero), "the automatic tuning's starting value, which it can go back to");
        }
    }

    [Test]
    public void Config_set_takes_a_good_value()
    {
        Assert.That(ConfigSet("tool.offset", "-1.25"), Is.Null);
        Assert.That(_store.Tool.Offset, Is.EqualTo(-1.25));
        Assert.That(ConfigSet("autosteer.nudgeDistance", "20.32"), Is.Null, "an imperial 8 in, rounded (#112)");
        Assert.That(_store.AutoSteer.NudgeDistance, Is.EqualTo(20));
    }

    [Test]
    public void A_setting_with_no_range_before_is_refused_now()
    {
        // These took any number, NaN included, before #1098.
        Assert.That(ConfigSet("gps.headingFusionWeight", "NaN"), Is.EqualTo("Heading fusion must be a number (not NaN)"));
        Assert.That(ConfigSet("machine.pin", "3,999"), Does.StartWith("Pin function must be one of"));
        Assert.That(_store.Machine.GetPinAssignment(3), Is.EqualTo(PinFunction.Section4));
        Assert.That(ConfigSet("tool.sectionColor", "0,1000000"), Does.StartWith("Section colour must be"));
        Assert.That(ConfigSet("display.uiScale", "120"), Does.StartWith("Screen scale must be one of 100, 115, 130, 150"));
    }

    [TestCase("Wheelbase", "NaN")]
    [TestCase("Wheelbase", "0")]
    [TestCase("Wheelbase", "1e400")]
    [TestCase("TrackWidth", "-Infinity")]
    public void A_wizard_field_is_held_to_its_settings_rule(string field, string value)
    {
        var w = new SteerWizardViewModel(_cfg, new InlineUiDispatcher(), Substitute.For<IAutoSteerService>());
        var dims = w.Steps.OfType<VehicleDimensionsStepViewModel>().Single();
        w.GoToStep(w.Steps.IndexOf(dims));
        dims.Wheelbase = 2.88;
        dims.TrackWidth = 1.8;

        string? why = RemoteServerWiring.SetWizardProp(_store, w, field, value);

        Assert.That(why, Is.Not.Null);
        Assert.That(dims.Wheelbase, Is.EqualTo(2.88));
        Assert.That(dims.TrackWidth, Is.EqualTo(1.8));
    }

    [Test]
    public void A_wizard_field_of_no_setting_takes_only_a_number()
    {
        var w = new SteerWizardViewModel(_cfg, new InlineUiDispatcher(), Substitute.For<IAutoSteerService>());
        var cpd = w.Steps.OfType<CpdCircleTestStepViewModel>().Single();
        w.GoToStep(w.Steps.IndexOf(cpd));
        double before = cpd.Diameter;

        Assert.That(RemoteServerWiring.SetWizardProp(_store, w, "Diameter", "NaN"), Is.EqualTo("Diameter must be a number"));
        Assert.That(cpd.Diameter, Is.EqualTo(before));
        Assert.That(RemoteServerWiring.SetWizardProp(_store, w, "Diameter", "24.5"), Is.Null);
        Assert.That(cpd.Diameter, Is.EqualTo(24.5));
    }

    [Test]
    public void Every_wizard_field_of_a_setting_names_one_there_is()
    {
        foreach (var step in typeof(SteerWizardViewModel).Assembly.GetTypes())
            foreach (var p in step.GetProperties())
                if (System.Reflection.CustomAttributeExtensions.GetCustomAttribute<SettingOfAttribute>(p) is { } of)
                    Assert.That(of.Rule, Is.Not.Null, step.Name + "." + p.Name);
    }

    // Every setting's value, to see that a refusal changed none.
    private string Snapshot()
    {
        var parts = new List<object> { _store };
        parts.AddRange(typeof(ConfigurationStore).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => typeof(SettingsObject).IsAssignableFrom(p.PropertyType)).Select(p => p.GetValue(_store)!));
        var sb = new System.Text.StringBuilder();
        foreach (var part in parts)
            foreach (var p in part.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            {
                if (p.GetIndexParameters().Length > 0 || p.GetMethod == null) continue;
                var v = p.GetValue(part);
                sb.Append(p.Name).Append('=')
                    .Append(v is System.Collections.IEnumerable e and not string ? string.Join(",", e.Cast<object>()) : v)
                    .Append(';');
            }
        return sb.ToString();
    }
}
