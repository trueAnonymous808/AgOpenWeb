// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>#109: Drive In with 2+ fields within 0.5 km offers a pick list (AgOpenGPS
/// FormDrivePicker) instead of opening a native dialog nothing shows.</summary>
[TestFixture]
public class DriveInPickTests
{
    private static (MainViewModel vm, MainViewModelBuilder b) Build(params NearbyField[] nearby)
    {
        var b = new MainViewModelBuilder();
        b.FieldService.FindFieldsNear(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<double>())
            .Returns(nearby);
        var vm = b.Build();
        vm.Latitude = 40.7;
        vm.Longitude = -74.0;
        return (vm, b);
    }

    [Test]
    public void TwoNearbyFields_RaisesThePickList()
    {
        var (vm, _) = Build(new NearbyField("North", "/f/North", 0.1, 5),
                            new NearbyField("South", "/f/South", 0.3, 7));
        IReadOnlyList<NearbyField>? offered = null;
        vm.DriveInPickRequested += l => offered = l;

        vm.DriveInCommand!.Execute(null);

        Assert.That(offered?.Select(f => f.Name), Is.EqualTo(new[] { "North", "South" }));
    }

    [Test]
    public void OneNearbyField_OpensItWithoutAPickList()
    {
        var (vm, _) = Build(new NearbyField("North", "/f/North", 0.1, 5));
        bool offered = false;
        vm.DriveInPickRequested += _ => offered = true;

        vm.DriveInCommand!.Execute(null);

        Assert.That(offered, Is.False);
    }

    [Test]
    public void TheFieldWorkedOn_StaysOpen()
    {
        var (vm, b) = Build(new NearbyField("North", "/f/North", 0.1, 5));
        vm.ActiveField = new AgOpenWeb.Models.Field { Name = "North", DirectoryPath = "/f/North" };
        vm.IsFieldOpen = true;
        string? failure = null;
        vm.FailureReported += m => failure = m;

        vm.DriveInCommand!.Execute(null);

        Assert.That(failure, Is.EqualTo("This field is open already"));
        Assert.That(vm.IsFieldOpen, Is.True);
        b.FieldService.DidNotReceive().LoadField(Arg.Any<string>());
    }

    [Test]
    public void ResumeLastJob_LeavesTheJobWorkedOnOpen()
    {
        var (vm, b) = Build();
        string? failure = null;
        vm.FailureReported += m => failure = m;
        b.JobService.ListAllJobs().Returns(new List<AgOpenWeb.Models.Job.JobSummary>());
        vm.ResumeLastJobCommand!.Execute(null);
        Assert.That(failure, Is.EqualTo("No job to resume yet"));

        vm.ActiveField = new AgOpenWeb.Models.Field { Name = "North", DirectoryPath = "/f/North" };
        vm.IsFieldOpen = true;
        b.JobService.ListAllJobs().Returns(new List<AgOpenWeb.Models.Job.JobSummary> { new(Guid.NewGuid(), "North", "Sowing", "Seeding", "", DateTime.UtcNow, null, DateTime.UtcNow, AgOpenWeb.Models.Job.JobStatus.InProgress) });
        b.JobService.ActiveJob.Returns(new AgOpenWeb.Models.Job.Job { TaskName = "Sowing" });
        vm.ResumeLastJobCommand!.Execute(null);

        Assert.That(failure, Is.EqualTo("This job is open already"));
        b.JobService.DidNotReceive().ResumeJob(Arg.Any<string>(), Arg.Any<string>());
    }

    [Test]
    public void DriveInOpen_OnlyAcceptsAFieldFromTheList()
    {
        var (vm, _) = Build(new NearbyField("North", "/f/North", 0.1, 5),
                            new NearbyField("South", "/f/South", 0.3, 7));
        string? failure = null;
        vm.FailureReported += m => failure = m;

        vm.DriveInOpen("North"); // no Drive In yet → nothing offered
        Assert.That(failure, Is.EqualTo("Press Drive In again"));

        failure = null;
        vm.DriveInCommand!.Execute(null);
        vm.DriveInOpen("Elsewhere");
        Assert.That(failure, Is.EqualTo("Press Drive In again"));

        failure = null;
        vm.DriveInOpen("south"); // case-insensitive, like field names elsewhere
        Assert.That(failure, Is.Null);
    }
}
