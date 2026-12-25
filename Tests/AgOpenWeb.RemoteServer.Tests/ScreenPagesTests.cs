// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The AgOpenGPS look shows Screen &amp; Alerts as two pages, Buttons &amp; Sounds and Display. The page itself
/// marks which section belongs where: told by the label's text, Buttons &amp; Sounds was empty in every
/// language but English, as the text is translated before js/aog-windows.js runs.
/// </summary>
public class ScreenPagesTests
{
    [Test]
    public void The_sections_of_buttons_and_sounds_are_marked_in_the_page()
    {
        var html = File.ReadAllText(Path.Combine(WwwRoot(), "index.html"));
        var panel = Regex.Match(html, "<div id=\"screenalerts\".*?<div id=\"vehtoolhub\"", RegexOptions.Singleline).Value;
        var marked = Regex.Matches(panel, "<div class=\"cfg-label[^\"]*\" data-part=\"buttons\">([^<]*)</div>")
            .Select(m => WebUtility.HtmlDecode(m.Groups[1].Value));
        Assert.That(marked, Is.EquivalentTo(new[] { "VT & Web Cards", "On-Screen Buttons", "Right Side Buttons", "Alerts & Sounds" }));
    }

    [Test]
    public void The_pages_are_not_told_apart_by_translated_text()
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "aog-windows.js"));
        Assert.That(js, Does.Contain("part = el.dataset.part || 'display'"));
        Assert.That(js, Does.Not.Match(@"\.test\([^)]*textContent"));
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
