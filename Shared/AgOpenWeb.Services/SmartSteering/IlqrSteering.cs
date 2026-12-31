// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// iLQR, the iterative linear quadratic regulator: a plan of six seconds with an angle of its own for every tenth of a second
/// (wait, turn in, hold, let go), not searched for but worked out: a backward and a forward pass over the horizon, a few times.
/// Its model knows how the motor eases onto its angle, how fast it can be, and the path's bends.
/// Signs: off to the right +, heading turned right +, angle + right.
/// </summary>
public sealed class IlqrSteering
{
    public const double StepS = 0.1;
    private const int N = 60;
    public double WeightHeading = 0.5, WeightAngle = 0.15, WeightMove = 0.3;
    public double AnswerPerS = 2.3, RateRadS = 0.3, WheelbaseM = 2.8, SpeedMs = 2, LimitRad = 0.6;
    /// <summary>The path's curvature at each step (1/m, + right), and the angle it wants where an angle asked then has come round.</summary>
    public readonly double[] Curvature = new double[N + 1], Wanted = new double[N + 1];
    /// <summary>Where the wheels stand when the angle asked now begins to act (rad), and the motor's own answer (1/s), without the tyres'.</summary>
    public double WheelsRad, MotorPerS = 2.3;
    /// <summary>
    /// How far beyond the wheels it may ask, in units of what drives the motor at its full speed. More changes nothing now, and is
    /// a jump to take back once the wheels are there: a geared motor of 5 deg/s got 18 jumps in 32 jobs that way, now 0 to 3.
    /// </summary>
    public const double Ahead = 2;
    private const double MinAheadRad = 3 * Math.PI / 180;
    /// <summary>
    /// What the measured motor is planned with: a little later and slower than measured. Believed 0.1 s too quick, half of 60
    /// machines never came to rest from 0.6 m off, a combine swung 0.7 m to either side for half a minute; believed too slow
    /// costs nothing. With these 1 of the 60 is left, and the straights on rough ground are no worse.
    /// </summary>
    public const double LaterS = 0.05, RateShare = 0.8;
    public int Steps => N;

    private readonly double[] _w = new double[N], _wNew = new double[N], _k = new double[N];
    private readonly double[,] _kx = new double[N, 4], _x = new double[N + 1, 4], _xNew = new double[N + 1, 4];
    private readonly double[] _vx = new double[4], _qx = new double[4], _qux = new double[4], _fu = new double[4], _t = new double[4];
    private readonly double[,] _vxx = new double[4, 4], _fx = new double[4, 4], _vf = new double[4, 4], _qxx = new double[4, 4];
    private bool _warm;
    private double _part;     // of a step, gone by since the plan was last moved on
    public void Forget() { _warm = false; _part = 0; }

    /// <summary>One step of the tractor under the angle asked.</summary>
    public void Move(ref double off, ref double heading, ref double wheels, double asked, double curvature, double dt)
    {
        double most = RateRadS * dt, go = Math.Clamp((1 - Math.Exp(-AnswerPerS * dt)) * (asked - wheels), -most, most);
        double middle = wheels + go / 2;
        wheels += go;
        double turned = SpeedMs * dt * (Math.Tan(middle) / WheelbaseM - curvature);
        off += SpeedMs * dt * Math.Sin(heading + turned / 2);
        heading += turned;
    }

    private double Cost(double[,] x, double[] w)
    {
        double sum = 0;
        for (int i = 0; i < N; i++)
        {
            double u = x[i + 1, 3], d = u - Wanted[i], over = Math.Abs(u) - LimitRad;
            sum += x[i + 1, 0] * x[i + 1, 0] + WeightHeading * x[i + 1, 1] * x[i + 1, 1] + WeightAngle * d * d + WeightMove * w[i] * w[i] + (over > 0 ? 1000 * over * over : 0);
        }
        return sum;
    }

    // The furthest from the wheels an angle asked drives the motor faster: what is asked beyond it changes nothing, and planned with
    // it the plan did not see any more what its angles did; it stayed with the first one that went from stop to stop.
    private double _reach;
    private double Within(double wheels, double asked) => Math.Clamp(asked, wheels - _reach, wheels + _reach);

    private void Run(double[,] x, double[] w)
    {
        for (int i = 0; i < N; i++)
        {
            double e = x[i, 0], h = x[i, 1], d = x[i, 2], u = Within(d, x[i, 3] + w[i]);
            w[i] = u - x[i, 3];
            Move(ref e, ref h, ref d, u, Curvature[i], StepS);
            x[i + 1, 0] = e; x[i + 1, 1] = h; x[i + 1, 2] = d; x[i + 1, 3] = u;
        }
    }

    /// <summary>The angle to ask for now (rad), from where the tractor will be when it begins to act.</summary>
    /// <param name="gone">Since the fix before (s), and until the next: the plan goes on by so much, and the angle changes by so much of it.</param>
    public double Solve(double off, double heading, double wheels, double lastAsked, double gone = StepS)
    {
        if (_warm)
        {
            _part += gone / StepS;
            int on = Math.Clamp((int)Math.Round(_part), 0, N);
            _part -= on;
            Array.Copy(_w, on, _w, 0, N - on);
            Array.Clear(_w, N - on, on);
        }
        else Array.Clear(_w);
        _reach = RateRadS * StepS / (1 - Math.Exp(-AnswerPerS * StepS));
        _x[0, 0] = off; _x[0, 1] = heading; _x[0, 2] = wheels; _x[0, 3] = Within(wheels, lastAsked);
        for (int j = 0; j < 4; j++) _xNew[0, j] = _x[0, j];
        Run(_x, _w);
        double cost = Cost(_x, _w);
        double keep = 1e-6;
        for (int round = 0; round < 12; round++)
        {
            Backward(keep);
            bool better = false;
            for (double a = 1; a > 0.02; a *= 0.4)
            {
                for (int i = 0; i < N; i++)
                {
                    double w = _w[i] + a * _k[i];
                    for (int j = 0; j < 4; j++) w += _kx[i, j] * (_xNew[i, j] - _x[i, j]);
                    double e = _xNew[i, 0], h = _xNew[i, 1], d = _xNew[i, 2], u = Within(d, _xNew[i, 3] + w);
                    _wNew[i] = u - _xNew[i, 3];
                    Move(ref e, ref h, ref d, u, Curvature[i], StepS);
                    _xNew[i + 1, 0] = e; _xNew[i + 1, 1] = h; _xNew[i + 1, 2] = d; _xNew[i + 1, 3] = u;
                }
                double now = Cost(_xNew, _wNew);
                if (!(now < cost)) continue;
                better = cost - now > 1e-4 * cost + 1e-9;
                cost = now;
                Array.Copy(_wNew, _w, N);
                Array.Copy(_xNew, _x, _x.Length);
                break;
            }
            if (!better) break;
        }
        _warm = true;
        double asked = _x[0, 3], left = gone / StepS;
        for (int i = 0; i < N && left > 1e-9; i++, left--) asked += _w[i] * Math.Min(1, left);
        // At full speed: the angle at which the plan lets the motor off it. Asked for only as far as the next step gets, a motor softer
        // than believed went at half its speed, and recorded routes were driven 24 cm off instead of 4.
        int way = Math.Sign(_x[1, 3] - wheels), full = 0;
        while (full < N && way * (_x[full + 1, 3] - _x[full, 2]) > 0.999 * _reach) full++;
        if (full > 0) asked = _x[full, 3];
        double most = Math.Max(MinAheadRad, Ahead * RateRadS * StepS / (1 - Math.Exp(-MotorPerS * StepS)));
        // From full speed one way to full speed the other in two steps: in one it jerked the steering wheel and gained nothing. (Smaller
        // steps begin the way back so late that a steering of 5 degrees a second ran 6 cm over the line.)
        asked = Math.Clamp(asked, lastAsked - 0.75 * most, lastAsked + 0.75 * most);
        asked = Math.Clamp(asked, -LimitRad, LimitRad);
        return Math.Clamp(asked, WheelsRad - most, WheelsRad + most);
    }

    private void Backward(double keep)
    {
        Array.Clear(_vx); Array.Clear(_vxx);
        double dt = StepS, v = SpeedMs;
        for (int i = N - 1; i >= 0; i--)
        {
            // the cost of the state it leads to, on top of what comes after
            double e1 = _x[i + 1, 0], h1 = _x[i + 1, 1], u1 = _x[i + 1, 3], over = Math.Abs(u1) - LimitRad;
            _vx[0] += 2 * e1; _vxx[0, 0] += 2;
            _vx[1] += 2 * WeightHeading * h1; _vxx[1, 1] += 2 * WeightHeading;
            _vx[3] += 2 * WeightAngle * (u1 - Wanted[i]) + (over > 0 ? 2000 * over * Math.Sign(u1) : 0);
            _vxx[3, 3] += 2 * WeightAngle + (over > 0 ? 2000 : 0);

            double pu = 1 - Math.Exp(-AnswerPerS * dt), pd = 1 - pu;   // (never asked for more than its full speed: Within)
            double middle = (_x[i, 2] + _x[i + 1, 2]) / 2, c = Math.Cos(middle), g = v * dt / (WheelbaseM * c * c);
            double hm = (_x[i, 1] + h1) / 2, s = v * dt * Math.Cos(hm);
            double hd = g * (1 + pd) / 2, hu = g * pu / 2;       // the heading by the wheels where they stood, and by the angle asked
            Array.Clear(_fx);
            _fx[0, 0] = 1; _fx[0, 1] = s; _fx[0, 2] = s * hd / 2; _fx[0, 3] = s * hu / 2;
            _fx[1, 1] = 1; _fx[1, 2] = hd; _fx[1, 3] = hu;
            _fx[2, 2] = pd; _fx[2, 3] = pu;
            _fx[3, 3] = 1;
            _fu[0] = s * hu / 2; _fu[1] = hu; _fu[2] = pu; _fu[3] = 1;

            for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++)
            {
                double sum = 0;
                for (int q = 0; q < 4; q++) sum += _vxx[a, q] * _fx[q, b];
                _vf[a, b] = sum;
            }
            double qu = 2 * WeightMove * _w[i], quu = 2 * WeightMove + keep;
            for (int a = 0; a < 4; a++)
            {
                qu += _fu[a] * _vx[a];
                double sum = 0;
                for (int q = 0; q < 4; q++) sum += _vxx[a, q] * _fu[q];
                _t[a] = sum;
            }
            for (int a = 0; a < 4; a++) quu += _fu[a] * _t[a];
            for (int b = 0; b < 4; b++)
            {
                double x1 = 0, ux = 0;
                for (int q = 0; q < 4; q++) { x1 += _fx[q, b] * _vx[q]; ux += _fu[q] * _vf[q, b]; }
                _qx[b] = x1; _qux[b] = ux;
                for (int a = 0; a < 4; a++)
                {
                    double sum = 0;
                    for (int q = 0; q < 4; q++) sum += _fx[q, a] * _vf[q, b];
                    _qxx[a, b] = sum;
                }
            }
            _k[i] = -qu / quu;
            for (int a = 0; a < 4; a++) _kx[i, a] = -_qux[a] / quu;
            double least = _x[i, 2] - _reach - u1, most = _x[i, 2] + _reach - u1;
            if (_k[i] < least || _k[i] > most)
            {
                // at the motor's full speed: the angle asked goes with the wheels, whatever else changes
                _k[i] = Math.Clamp(_k[i], least, most);
                _kx[i, 0] = _kx[i, 1] = 0; _kx[i, 2] = 1; _kx[i, 3] = -1;
            }
            for (int a = 0; a < 4; a++)
            {
                _vx[a] = _qx[a] + _qux[a] * _k[i] + _kx[i, a] * (qu + quu * _k[i]);
                for (int b = 0; b < 4; b++) _vxx[a, b] = _qxx[a, b] + _qux[a] * _kx[i, b] + _kx[i, a] * _qux[b] + _kx[i, a] * quu * _kx[i, b];
            }
        }
    }
}
