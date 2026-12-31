// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Job;
using AgOpenWeb.Models.State;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// Checklist 7.5 / 7.9 / 13.10: work done in a field is never dropped without a word.
/// Coverage is saved with a job; a field opened without one (Open Field Only) keeps its coverage
/// only if a job is made for it. Close Field asked first; opening another field didn't (it closes
/// the current one on the way), and the app stopping or going to the background didn't save the
/// field at all (iOS wrote the coverage to the field's root folder, which the job loader never reads).
/// </summary>
[TestFixture]
public class LeavingAFieldKeepsCoverageTests
{
    private string _dir = null!;
    private MainViewModelBuilder _b = null!;
    private Job? _activeJob;

    [SetUp]
    public void SetUp()
    {
        _dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aow-leave-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_dir);
        _b = new MainViewModelBuilder();
        _activeJob = null;
        _b.JobService.ActiveJob.Returns(_ => _activeJob);
        _b.JobService.CreateJob(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>())
            .Returns(ci => _activeJob = new Job { FieldName = ci.ArgAt<string>(0), TaskName = "2026-11-02" });
    }

    [TearDown]
    public void TearDown() { try { System.IO.Directory.Delete(_dir, true); } catch { } }

    /// <summary>A field open with no job, coverage painted in it.</summary>
    private MainViewModel FieldOnlyWithCoverage(int patches = 12)
    {
        var vm = _b.Build();
        vm.ActiveField = new Field { Name = "North", DirectoryPath = _dir };
        vm.IsFieldOpen = true;
        _b.CoverageMapService.PatchCount.Returns(patches);
        return vm;
    }

    [Test]
    public async Task OpeningAnotherField_AsksFirst_AndCancelStaysPut()
    {
        var vm = FieldOnlyWithCoverage();

        await vm.OpenFieldAsync("/elsewhere/South", "South");

        Assert.That(vm.State.UI.ActiveDialog, Is.EqualTo(DialogType.UnsavedCoverage), "the question, before anything closes");
        Assert.That(vm.ActiveField?.Name, Is.EqualTo("North"));
        _b.CoverageMapService.DidNotReceive().ClearAll();

        vm.CancelUnsavedCoverageCommand!.Execute(null);
        Assert.That(vm.ActiveField?.Name, Is.EqualTo("North"), "Cancel stays in the field");
        _b.CoverageMapService.DidNotReceive().ClearAll();
    }

    [Test]
    public async Task OpeningAnotherField_SaveToJob_SavesTheCoverageUnderTheNewJob()
    {
        var vm = FieldOnlyWithCoverage();
        await vm.OpenFieldAsync("/elsewhere/South", "South");

        vm.SaveCoverageToJobCommand!.Execute(null);

        _b.JobService.Received(1).CreateJob("North", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>());
        // The open goes on from the prompt and closes North first, saving on a background task.
        Assert.That(() => _b.CoverageMapService.ReceivedCalls().Any(c =>
                c.GetMethodInfo().Name == nameof(_b.CoverageMapService.SaveToFile) &&
                c.GetArguments() is [string dir, string task] && dir == _dir && task == "2026-11-02"),
            Is.True.After(3000, 20), "North's coverage saved under the new job");
    }

    [Test]
    public void SaveToJob_ThatCannotMakeTheJob_StaysInTheField()
    {
        var vm = FieldOnlyWithCoverage();
        _b.JobService.CreateJob(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>())
            .Throws(new System.IO.IOException("disk full"));
        string? failure = null;
        vm.FailureReported += m => failure = m;
        bool closed = false;
        Assert.That(vm.TryShowUnsavedCoverageGuard(() => closed = true), Is.True);

        vm.SaveCoverageToJobCommand!.Execute(null);

        Assert.That(closed, Is.False, "going on would close with no job and drop the coverage");
        Assert.That(failure, Does.Contain("disk full"));
        Assert.That(vm.ActiveField?.Name, Is.EqualTo("North"));
    }

    [Test]
    public async Task OpeningAField_WithNothingAtRisk_DoesNotAsk()
    {
        var vm = FieldOnlyWithCoverage(patches: 0);
        await vm.OpenFieldAsync("/elsewhere/South", "South");
        Assert.That(vm.State.UI.ActiveDialog, Is.Not.EqualTo(DialogType.UnsavedCoverage));
    }

    private static System.IO.IOException DiskFull() => new("There is not enough space on the disk", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);

    [Test]
    public async Task ADiskThatIsFull_IsToldWhileWorking_OnceAMinute_AndAgainAfterItWorked()
    {
        var vm = FieldOnlyWithCoverage();
        _activeJob = new Job { FieldName = "North", TaskName = "Spraying" };
        var told = new List<string>();
        vm.FailureReported += told.Add;
        bool full = true;
        _b.CoverageMapService.When(c => c.SaveToFile(_dir, "Spraying", Arg.Any<int>())).Do(_ => { if (full) throw DiskFull(); });

        await vm.TryAutosaveCoverageAsync();
        await vm.TryAutosaveCoverageAsync();
        Assert.That(told, Has.Count.EqualTo(1));
        Assert.That(told[0], Does.Contain("the storage is full"));

        full = false;
        await vm.TryAutosaveCoverageAsync();
        full = true;
        await vm.TryAutosaveCoverageAsync();
        Assert.That(told, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task ClosingAField_ThatCannotBeSaved_IsTold()
    {
        var vm = FieldOnlyWithCoverage();
        _activeJob = new Job { FieldName = "North", TaskName = "Spraying" };
        var told = new List<string>();
        vm.FailureReported += told.Add;
        _b.CoverageMapService.When(c => c.SaveToFile(_dir, "Spraying")).Do(_ => throw new UnauthorizedAccessException());

        await vm.CloseFieldAsync();

        Assert.That(told, Has.Some.Contains("could not be saved: the storage cannot be written"));
    }

    [Test]
    public void ASaveThatKeepsFailing_IsToldEveryMinute()
    {
        var told = new List<string>();
        var watch = new SaveWatch(told.Add);
        for (int s = 0; s < 180; s += 10) watch.Failed(DiskFull(), s);
        Assert.That(told, Has.Count.EqualTo(3));
    }

    [Test]
    public void Exit_WithAJob_SavesItsCoverageAndTheField()
    {
        var vm = FieldOnlyWithCoverage();
        _activeJob = new Job { FieldName = "North", TaskName = "Spraying" };

        Assert.That(vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5)), Is.True);

        _b.CoverageMapService.Received(1).SaveToFile(_dir, "Spraying");
        _b.JobService.DidNotReceive().CreateJob(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>());
        _b.FieldService.Received().SaveField(Arg.Is<Field>(f => f.Name == "North"));
        _b.CoverageMapService.DidNotReceive().SaveToFile(_dir);   // the field's root: never read back
    }

    [Test]
    public void Exit_WorkedWithNoJob_SavesTheCoverageToANewJob()
    {
        var vm = FieldOnlyWithCoverage();

        Assert.That(vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5)), Is.True);

        _b.JobService.Received(1).CreateJob("North", Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>());
        _b.CoverageMapService.Received(1).SaveToFile(_dir, "2026-11-02");
    }

    [Test]
    public void Exit_NothingWorked_MakesNoJob()
    {
        var vm = FieldOnlyWithCoverage(patches: 0);

        Assert.That(vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5)), Is.True);

        _b.JobService.DidNotReceive().CreateJob(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>());
        _b.CoverageMapService.DidNotReceive().SaveToFile(Arg.Any<string>(), Arg.Any<string>());
        _b.FieldService.Received().SaveField(Arg.Is<Field>(f => f.Name == "North"));
    }

    // #1244: worked with no job, nothing reached the disk until the field was closed, so a power cut
    // (a tractor's key turned off) lost all of it. The autosave now keeps it in jobs/_unsaved.
    [Test]
    public async Task Autosave_WorkedWithNoJob_KeepsTheCoverageInUnsaved()
    {
        var vm = FieldOnlyWithCoverage();

        await vm.TryAutosaveCoverageAsync();

        _b.CoverageMapService.Received(1).SaveToFile(_dir, "_unsaved", Arg.Any<int>());
    }

    [Test]
    public async Task Autosave_NoJobAndNothingWorked_WritesNothing()
    {
        var vm = FieldOnlyWithCoverage(patches: 0);

        await vm.TryAutosaveCoverageAsync();

        _b.CoverageMapService.DidNotReceiveWithAnyArgs().SaveToFile("", "", 0);
    }

    [Test]
    public async Task Autosave_WithAJob_SavesUnderTheJob()
    {
        var vm = FieldOnlyWithCoverage();
        _activeJob = new Job { FieldName = "North", TaskName = "Spraying" };

        _b.CoverageMapService.TimesCleared.Returns(7); // the area it is asked for: closed meanwhile, it writes nothing
        await vm.TryAutosaveCoverageAsync();

        _b.CoverageMapService.Received(1).SaveToFile(_dir, "Spraying", 7);
        _b.CoverageMapService.DidNotReceive().SaveToFile(_dir, "_unsaved", Arg.Any<int>());
    }

    // A close that comes with no job and coverage still painted (no prompt on its way) keeps it in
    // jobs/_unsaved: the next open makes a job of it. Nothing is deleted.
    [Test]
    public async Task Close_WithNoJobAndCoverage_KeepsItInUnsaved()
    {
        var vm = FieldOnlyWithCoverage();

        await vm.CloseFieldAsync();

        _b.CoverageMapService.Received(1).SaveToFile(_dir, "_unsaved");
        _b.JobService.DidNotReceive().DiscardUnsavedCoverage(Arg.Any<string>());
    }

    [Test]
    public async Task Close_WithAJob_SavesUnderItAndRemovesUnsaved()
    {
        var vm = FieldOnlyWithCoverage();
        _activeJob = new Job { FieldName = "North", TaskName = "Spraying" };

        await vm.CloseFieldAsync();

        _b.CoverageMapService.Received(1).SaveToFile(_dir, "Spraying");
        _b.JobService.Received(1).DiscardUnsavedCoverage("North");
    }

    [Test]
    public void Discard_DropsTheCoverageBeforeTheCloseRuns()
    {
        var vm = FieldOnlyWithCoverage();
        int clearedBeforeClose = -1;
        Assert.That(vm.TryShowUnsavedCoverageGuard(() =>
            clearedBeforeClose = _b.CoverageMapService.ReceivedCalls().Count(c => c.GetMethodInfo().Name == "ClearAll")), Is.True);

        vm.DiscardCoverageAndCloseCommand!.Execute(null);

        Assert.That(clearedBeforeClose, Is.EqualTo(1), "the close finds nothing to keep");
    }

    // An autosave still writing jobs/_unsaved put the discarded coverage back after its folder was deleted: the next open
    // made a job of it.
    [Test]
    public async Task Discarded_while_an_autosave_writes_it_the_folder_goes_once_that_is_done()
    {
        var vm = FieldOnlyWithCoverage();
        using var writing = new ManualResetEventSlim();
        using var disk = new ManualResetEventSlim();
        _b.CoverageMapService.When(c => c.SaveToFile(_dir, "_unsaved", Arg.Any<int>())).Do(_ => { writing.Set(); disk.Wait(10_000); });
        var autosave = vm.TryAutosaveCoverageAsync();
        Assert.That(writing.Wait(10_000), Is.True);

        _b.CoverageMapService.PatchCount.Returns(0); // discarded
        var close = vm.CloseFieldAsync();
        await Task.Delay(300);
        _b.JobService.DidNotReceive().DiscardUnsavedCoverage(Arg.Any<string>());

        disk.Set();
        await autosave;
        await close;
        _b.JobService.Received(1).DiscardUnsavedCoverage("North");
    }

    [Test]
    public void Exit_RemovesUnsavedOnceTheCoverageIsInAJob()
    {
        var vm = FieldOnlyWithCoverage();

        Assert.That(vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5)), Is.True);

        Received.InOrder(() =>
        {
            _b.CoverageMapService.SaveToFile(_dir, "2026-11-02");
            _b.JobService.DiscardUnsavedCoverage("North");
        });
    }

    [Test]
    public void Exit_NoFieldOpen_DoesNothing()
    {
        var vm = _b.Build();
        Assert.That(vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(5)), Is.True);
        _b.FieldService.DidNotReceive().SaveField(Arg.Any<Field>());
    }
}
