// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>After a power cut the field and the job that were open are open again, after an ordinary end nothing is.</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class UnfinishedWorkTests
{
    private string _dir = null!, _fields = null!;

    /// <summary>One run of the program on the same disk: its field, job and state services are the real ones.</summary>
    private sealed class Run
    {
        public required MainViewModel Vm;
        public required UnfinishedWork Work;
        public required JobService Jobs;
        public required FieldService Fields;
        public required PersistentStateService State;
        public required IConfigurationService Config;
        public readonly List<string> Told = new();
        public void Seconds(int s) { for (int i = 0; i < s / 5; i++) Work.Tick(); }
    }

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _dir = Path.Combine(Path.GetTempPath(), "aow-unfinished-" + Guid.NewGuid().ToString("N"));
        _fields = Path.Combine(_dir, "Fields");
        foreach (var name in new[] { "North", "South" })
        {
            Directory.CreateDirectory(Path.Combine(_fields, name));
            GeoJsonFieldService.Save(new Field { Name = name, DirectoryPath = Path.Combine(_fields, name), Origin = new Position { Latitude = 50, Longitude = 10 } }, tracks: null);
        }
    }

    [TearDown]
    public void TearDown()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<Run> StartAsync()
    {
        var b = new MainViewModelBuilder();
        var fields = new FieldService();
        var jobs = new JobService(() => _fields);
        b.FieldService = fields;
        b.JobService = jobs;
        b.SettingsService.Settings.Returns(new AppSettings { FieldsDirectory = _fields });
        b.ConfigurationService.Store.Returns(ConfigurationStore.Instance);
        var state = new PersistentStateService(new PersistentAppState(), _dir);
        state.Load();
        var vm = b.Build();
        var work = new UnfinishedWork(vm, state, fields, jobs, b.SettingsService, b.ConfigurationService, new ManualUiTimerFactory(), NullLogger<UnfinishedWork>.Instance);
        var run = new Run { Vm = vm, Work = work, Jobs = jobs, Fields = fields, State = state, Config = b.ConfigurationService };
        vm.FailureReported += run.Told.Add;
        await work.Start();
        return run;
    }

    private string At(string field) => Path.Combine(_fields, field);

    [Test]
    public async Task After_a_power_cut_the_field_and_the_job_are_open_again()
    {
        var first = await StartAsync();
        await first.Vm.OpenFieldStartingNewJobAsync(At("North"), "North", "Seeding", "", "older");
        await first.Vm.OpenFieldStartingNewJobAsync(At("South"), "South", "Seeding", "", "spring wheat");
        await first.Vm.OpenFieldStartingNewJobAsync(At("South"), "South", "Spraying", "", "another");
        await first.Vm.OpenFieldResumingJobAsync(At("South"), "South", "spring wheat");
        // (the power goes: nothing is closed)

        var next = await StartAsync();

        Assert.That(next.Fields.ActiveField?.Name, Is.EqualTo("South"));
        Assert.That(next.Jobs.ActiveJob?.TaskName, Is.EqualTo("spring wheat"));
        Assert.That(next.Vm.IsAutoSteerEngaged, Is.False);
        next.Seconds(5);
        Assert.That(next.Told, Has.Some.Contains("AutoSteer and the sections are off"));

        // and again, also when the power goes a second time soon after
        var third = await StartAsync();
        Assert.That(third.Jobs.ActiveJob?.TaskName, Is.EqualTo("spring wheat"));
    }

    [Test]
    public async Task What_is_told_waits_for_somebody_to_read_it()
    {
        var first = await StartAsync();
        await first.Vm.OpenFieldAsync(At("North"), "North");
        var next = await StartAsync();
        bool there = false;
        next.Work.Watched = () => there;
        next.Seconds(60);
        Assert.That(next.Told, Is.Empty);
        there = true;
        next.Seconds(10);
        Assert.That(next.Told, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task A_field_open_without_a_job_is_open_again_without_one()
    {
        var first = await StartAsync();
        await first.Vm.OpenFieldOnlyAsync(At("North"), "North");
        var next = await StartAsync();
        Assert.That(next.Fields.ActiveField?.Name, Is.EqualTo("North"));
        Assert.That(next.Jobs.ActiveJob, Is.Null);
    }

    [Test]
    public async Task After_closing_the_field_nothing_is_opened()
    {
        var first = await StartAsync();
        await first.Vm.OpenFieldAsync(At("North"), "North");
        await first.Vm.CloseFieldAsync();
        var next = await StartAsync();
        Assert.That(next.Fields.ActiveField, Is.Null);
    }

    [Test]
    public async Task After_ending_the_program_as_usual_nothing_is_opened()
    {
        var first = await StartAsync();
        await first.Vm.OpenFieldAsync(At("North"), "North");
        first.Vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5));
        first.Work.EndedAsUsual();
        first.State.Save();
        var next = await StartAsync();
        Assert.That(next.Fields.ActiveField, Is.Null);
    }

    [Test]
    public async Task A_field_that_brings_the_program_down_is_left_closed_in_the_end()
    {
        var run = await StartAsync();
        await run.Vm.OpenFieldAsync(At("North"), "North");
        for (int i = 0; i < UnfinishedWork.MostTries; i++)
        {
            run = await StartAsync();
            Assert.That(run.Fields.ActiveField?.Name, Is.EqualTo("North"), $"start {i + 1}");
            run.Seconds(10);
        }
        run = await StartAsync();
        Assert.That(run.Fields.ActiveField, Is.Null);
        run.Seconds(5);
        Assert.That(run.Told, Has.Some.Contains("was not opened again"));
        Assert.That((await StartAsync()).Fields.ActiveField, Is.Null, "nor at the next start");
    }

    [Test]
    public async Task Power_cuts_far_apart_do_not_add_up()
    {
        var run = await StartAsync();
        await run.Vm.OpenFieldAsync(At("North"), "North");
        for (int i = 0; i < 2 * UnfinishedWork.MostTries; i++)
        {
            run = await StartAsync();
            Assert.That(run.Fields.ActiveField?.Name, Is.EqualTo("North"), $"start {i + 1}");
            run.Seconds(40);
        }
    }

    [Test]
    public async Task A_field_deleted_since_is_not_missed()
    {
        var first = await StartAsync();
        await first.Vm.OpenFieldAsync(At("North"), "North");
        Directory.Delete(Path.Combine(_fields, "North"), true);
        var next = await StartAsync();
        Assert.That(next.Fields.ActiveField, Is.Null);
        Assert.That(next.State.State.OpenField, Is.Empty);
    }

    [Test]
    public async Task Settings_changed_and_not_saved_are_written_after_half_a_minute()
    {
        var run = await StartAsync();
        var store = ConfigurationStore.Instance;
        (store.ActiveVehicleProfileName, store.ActiveToolProfileName) = ("Puma", "Sprayer");
        run.Seconds(120);
        run.Config.DidNotReceive().SaveProfiles(Arg.Any<string>(), Arg.Any<string>());
        store.MarkChanged();
        run.Seconds(25);
        run.Config.DidNotReceive().SaveProfiles(Arg.Any<string>(), Arg.Any<string>());
        run.Seconds(5);
        run.Config.Received(1).SaveProfiles("Puma", "Sprayer");
    }

    [Test]
    public async Task The_view_is_kept_through_a_power_cut()
    {
        var run = await StartAsync();
        run.State.State.IsDayMode = !run.State.State.IsDayMode;
        bool day = run.State.State.IsDayMode;
        run.Seconds(60);
        Assert.That((await StartAsync()).State.State.IsDayMode, Is.EqualTo(day));
    }
}
