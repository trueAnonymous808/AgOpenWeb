// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Threading;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A log that cannot be written (the Windows event log refusing it, a full disk) is no reason to stop
/// steering: the logging library throws it at whoever logged, which was the GPS cycle, and then at the host
/// loop reporting that, which ended the program.
/// </summary>
[TestFixture]
public class FailingLogTests
{
    private sealed class TestLog(List<string>? kept) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => kept is null ? throw new InvalidOperationException("no scope") : null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (kept is null) throw new System.IO.IOException("the log is full");
            lock (kept) kept.Add(formatter(state, exception));
        }
        public void Dispose() { }
    }

    [Test]
    public void A_log_that_cannot_be_written_is_not_thrown_at_the_one_who_logs_and_the_others_still_get_it()
    {
        var kept = new List<string>();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(new TestLog(null)).AddProvider(new TestLog(kept)).SetMinimumLevel(LogLevel.Information));
        services.AddBackendServices();
        // (only the logging is asked for: the rest of the backend is not built)
        using var sp = services.BuildServiceProvider();
        var log = sp.GetRequiredService<ILogger<FailingLogTests>>();

        Assert.DoesNotThrow(() => { using (log.BeginScope("x")) log.LogWarning("No GPS input for {Ms} ms", 748355); });
        log.LogDebug("below the level set");
        sp.GetRequiredService<ILoggerFactory>().CreateLogger("HostLoop").LogError("second");

        Assert.That(kept, Is.EqualTo(new[] { "No GPS input for 748355 ms", "second" }), "the working log has both, and the level holds");
    }

    [Test]
    public void The_host_loop_goes_on_when_neither_the_work_nor_its_log_succeeds()
    {
        using var loop = new HostLoopDispatcher { Logger = new TestLog(null) };
        using var ran = new ManualResetEventSlim();
        loop.Post(() => throw new InvalidOperationException("work"));
        loop.Post(ran.Set);
        Assert.That(ran.Wait(5000), Is.True);
    }
}
