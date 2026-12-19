using System;

namespace QuickAudioSwitcher.Core.Services.Ui
{
    /// <summary>
    /// Damped spring with SwiftUI-style parameters. Pure maths (no WPF), so it can be unit-tested and reused by every
    /// island animation (morph, press, lens, list reorder).
    /// <para>
    /// <c>Response</c> is the period of an undamped oscillation in seconds (smaller = snappier).
    /// <c>DampingFraction</c> is 1.0 for no overshoot, below 1.0 for a bounce (0.7 is a soft overshoot).
    /// </para>
    /// </summary>
    public sealed class SpringSolver
    {
        private const double SubStep = 1.0 / 240.0;
        private const double MaxFrame = 0.1;

        public double Response { get; }
        public double DampingFraction { get; }
        public double Target { get; set; }
        public double Value { get; private set; }
        public double Velocity { get; private set; }
        public double RestThreshold { get; set; } = 0.001;

        private readonly double _stiffness;
        private readonly double _damping;

        public SpringSolver(double response = 0.42, double dampingFraction = 0.78, double initial = 0)
        {
            Response = Math.Clamp(double.IsFinite(response) ? response : 0.42, 0.05, 5.0);
            DampingFraction = Math.Clamp(double.IsFinite(dampingFraction) ? dampingFraction : 0.78, 0.05, 2.0);
            double omega = 2.0 * Math.PI / Response;
            _stiffness = omega * omega;
            _damping = 2.0 * DampingFraction * omega;
            Value = Target = initial;
        }

        public bool IsSettled =>
            Math.Abs(Target - Value) <= RestThreshold && Math.Abs(Velocity) <= RestThreshold * 4;

        /// <summary>Jumps to a value with no motion (used when Windows asks for reduced animation).</summary>
        public void Snap(double value)
        {
            Value = Target = value;
            Velocity = 0;
        }

        /// <summary>Gives the spring an initial kick (e.g. the notice "bounce").</summary>
        public void Impulse(double velocity) => Velocity += velocity;

        /// <summary>Advances by <paramref name="dt"/> seconds with fixed sub-steps (stable for any frame time).</summary>
        public double Step(double dt)
        {
            if (!double.IsFinite(dt) || dt <= 0) return Value;
            dt = Math.Min(dt, MaxFrame);

            while (dt > 1e-9)
            {
                double h = Math.Min(dt, SubStep);
                double accel = _stiffness * (Target - Value) - _damping * Velocity;
                Velocity += accel * h;      // semi-implicit Euler: stable for stiff springs
                Value += Velocity * h;
                dt -= h;
            }

            if (IsSettled) Snap(Target);
            return Value;
        }
    }
}
