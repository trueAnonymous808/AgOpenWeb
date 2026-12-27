// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The page's translation of the steer wizard's texts (js/wizard-text.js), run under node with the real Hungarian
/// dictionary: sentence by sentence, the figures of a test's result put back in their places.
/// </summary>
[TestFixture]
public class WizardTextPageTests
{
    private static string Page(string function, string text, bool english = false) => Run(function, text, english, "");

    private static string Run(string function, string text, bool english, string more)
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        var www = Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
        var main = $"const I18n = {{ dict: {(english ? "null" : File.ReadAllText(Path.Combine(www, "i18n", "hu.json")))} }};\n"
            + File.ReadAllText(Path.Combine(www, "js", "operator-text.js")) + File.ReadAllText(Path.Combine(www, "js", "wizard-text.js"))
            + more + $"\nprocess.stdout.write({function}(JSON.parse(process.argv[2])));";
        var file = Path.Combine(Path.GetTempPath(), $"wizard-text-{Guid.NewGuid():N}.js");
        File.WriteAllText(file, main);
        try
        {
            var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
            psi.ArgumentList.Add(file);
            psi.ArgumentList.Add(System.Text.Json.JsonSerializer.Serialize(text));
            Process p;
            try { p = Process.Start(psi)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.That(p.ExitCode, Is.Zero, error);
            return output;
        }
        finally { File.Delete(file); }
    }

    [TestCase("1. Point wheels straight ahead\nKeep hands clear.", "1. Állítsd a kerekeket egyenesen előre\nNe nyúlj a kormányhoz.")]
    [TestCase("CPD set to 110 — circle 14.2 m, calculated angle 21.0°, sensor 20.3°. Measured without RTK Fixed — check the result.",
        "CPD beállítva: 110 — kör 14.2 m, számított szög 21.0°, szenzor 20.3°. RTK fix nélkül mérve — ellenőrizd az eredményt.")]
    [TestCase("Motor direction: Inverted\nMinimum PWM: 40", "Motor iránya: Fordított\nLegkisebb PWM: 40")]
    [TestCase("Not tested: the WAS zero, the roll zero. AutoSteer will steer with the values as typed; a sensor or motor wired the other way was not caught.",
        "Nem lett kipróbálva: a szögszenzor nullázása, a dőlés nullázása. Az automata kormányzás a beírt értékekkel fog kormányozni; a fordítva bekötött szenzor vagy motor nem derült ki.")]
    [TestCase("A sentence nobody knows. Keep hands clear.", "A sentence nobody knows. Ne nyúlj a kormányhoz.")]
    public void Every_sentence_is_translated_and_keeps_its_figures(string english, string expected) =>
        Assert.That(Page("wizardText", english), Is.EqualTo(expected));

    [Test]
    public void In_English_the_text_is_the_hosts() =>
        Assert.That(Page("wizardText", "Minimum PWM: 40. Keep hands clear.", english: true), Is.EqualTo("Minimum PWM: 40. Keep hands clear."));

    [TestCase("Close the field first.", "Előbb zárd be a táblát.")]
    [TestCase("AutoSteer off: Pressure sensor 80% reached the trip point (75%)",
        "Automata kormányzás ki: Nyomás érzékelő: 80%, elérte a lekapcsolási pontot (75%)")]
    [TestCase("Working width must be 0.1 to 50 m (not 77 m)", "Munkaszélesség: 0.1 és 50 m között lehet (77 m nem jó)")]
    [TestCase("There is already a track called 'left'", "Már van „left” nevű vonal")]   // the operator's own name
    [TestCase("GPS position rate: only 5 a second, 10 expected. Set the GPS receiver to send its positions at that rate",
        "GPS helyzet gyakorisága: csak 5 másodpercenként, 10 helyett. Állítsd a GPS vevőt erre az ütemre")]
    [TestCase("AutoSteer, the sections and the steer wizard turned off at 10:11:12: the screen in control lost its connection",
        "10:11:12-kor kikapcsolt: Automata kormányzás, a szakaszok és a kormányzás varázsló. A vezérlő képernyő elvesztette a kapcsolatot")]
    [TestCase("Something new: x", "Something new: x")]
    // The answers of the NTRIP Test button.
    [TestCase("Error: Cannot reach caster.example:2101. Is the base station or caster switched on?",
        "Hiba: Nem érhető el: caster.example:2101. Be van kapcsolva a bázisállomás vagy a szolgáltatás?")]
    [TestCase("Error: Cannot find caster.example: check the address and your internet connection.",
        "Hiba: Nem található: caster.example, ellenőrizd a címet és az internetkapcsolatot.")]
    [TestCase("Error: Mount point not found: the caster has VRS3. Capital and small letters matter.",
        "Hiba: A csatolási pont nem található: a szolgáltatásnál VRS3 van. A kis- és nagybetű számít.")]
    [TestCase("Error: Authentication failed (check username and password)", "Hiba: Sikertelen bejelentkezés (ellenőrizd a felhasználónevet és a jelszót)")]
    [TestCase("Error: No answer from 10.0.0.5:2101.", "Hiba: Nem válaszol: 10.0.0.5:2101.")]
    public void The_hosts_notices_are_translated(string english, string expected) =>
        Assert.That(Page("hostText", english), Is.EqualTo(expected));

    // Seen on 2026-12-27: told in English for good, as it came before the language's words had been fetched.
    [TestCase("let was = I18n.dict; I18n.dict = null; showHostToast(m, true); I18n.dict = was; words();", "10:11:12-kor kikapcsolt: a szakaszok. A vezérlő képernyő elvesztette a kapcsolatot")]
    [TestCase("showHostToast(m, true); words();", "10:11:12-kor kikapcsolt: a szakaszok. A vezérlő képernyő elvesztette a kapcsolatot")]
    [TestCase("showHostToast(m, true); showToast('Mentve'); words();", "Mentve")]
    [TestCase("showHostToast(m, true); tapped(); words();", "")]
    public void A_notice_that_came_before_the_languages_words_is_shown_in_them(string happens, string shown)
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        string alerts = File.ReadAllText(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", "alerts.js")).ReplaceLineEndings("\n");
        int from = alerts.IndexOf("function showToast(", StringComparison.Ordinal), to = alerts.IndexOf("// ---- Alert sounds", StringComparison.Ordinal);
        string page = "\nconst classes = new Set(); let words, tapped, toastMsg = '', toastStays = '', toastTimer;\n"
            + "const toast = { textContent: '', addEventListener: (_, f) => tapped = () => f({ stopPropagation() {} }), classList: { add: c => classes.add(c), remove: c => classes.delete(c),"
            + " contains: c => classes.has(c), toggle: (c, on) => on ? classes.add(c) : classes.delete(c) } };\n"
            + "const document = { getElementById: () => toast }; function addEventListener(_, f) { words = f; }\n"
            + alerts[from..to] + "function run(m) { " + happens + " clearTimeout(toastTimer); return classes.has('show') ? toast.textContent : ''; }\n";
        Assert.That(Run("run", "the sections turned off at 10:11:12: the screen in control lost its connection", false, page), Is.EqualTo(shown));
    }

    [Test]
    public void A_profiles_summary_has_its_labels_translated() =>
        Assert.That(Page("profileText", "Type: Tractor\nWheelbase: 2.50 m"), Is.EqualTo("Típus: Traktor\nTengelytáv: 2.50 m"));
}
