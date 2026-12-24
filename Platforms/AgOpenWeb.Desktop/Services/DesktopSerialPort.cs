// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO.Ports;
using AgOpenWeb.Services.Serial;

namespace AgOpenWeb.Desktop.Services;

/// <summary>A serial port of the computer, opened as AgIO does: 8N1, DTR and RTS on (a Teensy or Arduino sends nothing without).</summary>
public sealed class DesktopSerialPort : IHostSerialPort
{
    private readonly SerialPort _port;

    public DesktopSerialPort(string name, int baud)
    {
        _port = new SerialPort(name, baud, Parity.None, 8, StopBits.One)
        {
            DtrEnable = true, RtsEnable = true, ReadTimeout = 250, WriteTimeout = 500, ReadBufferSize = 65536,
        };
        try
        {
            _port.Open();
            _port.DiscardInBuffer();
        }
        catch
        {
            _port.Dispose();
            throw;
        }
    }

    public int Read(byte[] buffer)
    {
        try { return _port.Read(buffer, 0, buffer.Length); }
        catch (TimeoutException) { return 0; }
    }

    public void Write(byte[] data) => _port.Write(data, 0, data.Length);

    public void Dispose()
    {
        try { _port.Dispose(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }   // unplugged
    }
}
