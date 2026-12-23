// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>"On while half inside" (AgOpenGPS setTool_isSectionHalfIn): a section over the fence works on while half of it is in.</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionHalfInTests
{
    private SectionControlService _service = null!;

    private static BoundaryPolygon Square(double x0, double y0, double x1, double y1)
    {
        var poly = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) }) poly.Points.Add(new BoundaryPoint(e, n, 0));
        poly.UpdateBounds();
        return poly;
    }

    private void Field(bool halfIn, bool offWhenOut)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 3;
        for (int i = 0; i < 3; i++) config.Tool.SetSectionWidth(i, 200);   // 2 m each
        config.Tool.Offset = 0;
        config.Tool.IsSectionOffWhenOut = offWhenOut;
        config.Tool.IsSectionHalfIn = halfIn;
        var boundary = new Boundary { OuterBoundary = Square(0, 0, 200, 200) };
        boundary.InnerBoundaries.Add(Square(90, 90, 110, 110));
        _service = new SectionControlService(Substitute.For<IToolPositionService>(), Substitute.For<ICoverageMapService>(), config);
        _service.SetFieldContext(new AgOpenWeb.Models.Sections.SectionFieldContext(boundary, null, true, false));
        _service.SetAllAuto();
        _service.MasterState = SectionMasterState.Auto;
    }

    private bool On(int section, double e, double n)
    {
        for (int i = 0; i < 15; i++) _service.Update(new Vec3(e, n, 0), 0, 0, 2.0);
        return _service.SectionStates[section].IsOn;
    }

    [TestCase(true, true, 0.5, true)]      // the middle section 75 % in
    [TestCase(true, false, 0.5, true)]
    [TestCase(false, true, 0.5, false)]    // off: as before
    [TestCase(true, true, -0.5, false)]    // 25 % in
    [TestCase(true, false, -0.5, false)]   // it goes before "Off outside boundary"
    public void At_the_fence(bool halfIn, bool offWhenOut, double e, bool on)
    {
        Field(halfIn, offWhenOut);
        Assert.That(On(1, e, 50), Is.EqualTo(on));
    }

    [Test]
    public void Nothing_is_applied_on_an_obstacle()
    {
        Field(halfIn: true, offWhenOut: true);
        Assert.That(On(1, 110.5, 60), Is.True);
        Assert.That(On(1, 110.5, 100), Is.False, "a quarter of it over the obstacle");
        Assert.That(On(2, 110.5, 100), Is.True);
    }
}
