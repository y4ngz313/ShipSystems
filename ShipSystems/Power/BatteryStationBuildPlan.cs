using System;

namespace Y4NGZCompany.ShipSystems.Power
{
    /// <summary>
    /// The exterior battery station's first-time build, split over frames. The plan runs one row of
    /// <see cref="Frames"/> per <see cref="Advance"/>, and the station calls it once a frame;
    /// <see cref="RunToCompletion"/> builds the whole station in one call.
    ///
    /// <para>The station's root stays inactive until the last row, which activates it and then runs
    /// everything that reads renderer bounds (the damage collider, the broken drop) in that same
    /// frame: bounds of inactive renderers are not reliable. The damage collider is measured while
    /// the root still sits at its identity pose under the ship, and only then does the root take its
    /// layout pose. <see cref="RootActive"/> and <see cref="InteractionReachable"/> are the gates the
    /// station reads; before completion no trigger, position or damage target is offered.
    /// <see cref="Step.AttachWorkingSpark"/> only arms the spark copy, which the first working tick
    /// after completion makes on the active root, so the completion row keeps
    /// <see cref="Step.PlaceRoot"/> as its one heavy step; and <see cref="Step.StandSearch"/> starts
    /// a resumable search before the completion row. The station drains that cursor in later frames
    /// before advancing the plan, so PlaceRoot only applies the searched pose. Audio sources are also
    /// prepared on separate inactive frames.</para>
    ///
    /// <para>Engine-free so the regression suite drives it with recording actions; the station
    /// supplies the real ones.</para>
    /// </summary>
    internal sealed class BatteryStationBuildPlan
    {
        internal enum Step
        {
            CreateRoot,
            BuildVisuals,
            BuildScanNode,
            BuildSocketInteract,
            ResolveSparkSource,
            StandSearch,
            PrepareWorkingAudio,
            PrepareAlarmAudio,
            PrepareBrokenAudio,
            ActivateRoot,
            BuildDamageReceiver,
            AttachWorkingSpark,
            PlaceRoot,
            RefreshVisuals,
        }

        internal static readonly int StepCount = Enum.GetValues(typeof(Step)).Length;

        // One row per frame, in build order. The last row is the completion frame: activation first,
        // then the bounds readers on the unposed root, then the layout pose and the visual state the
        // controller holds.
        private static readonly Step[][] Frames =
        {
            new[] { Step.CreateRoot },
            new[] { Step.BuildVisuals },
            new[] { Step.BuildScanNode, Step.BuildSocketInteract },
            new[] { Step.ResolveSparkSource },
            new[] { Step.StandSearch },
            new[] { Step.PrepareWorkingAudio },
            new[] { Step.PrepareAlarmAudio },
            new[] { Step.PrepareBrokenAudio },
            new[] { Step.ActivateRoot, Step.BuildDamageReceiver, Step.AttachWorkingSpark, Step.PlaceRoot, Step.RefreshVisuals },
        };

        private readonly Action<Step> _run;
        private int _frame;
        private int _stepInFrame;

        internal BatteryStationBuildPlan(Action<Step> run)
        {
            _run = run ?? throw new ArgumentNullException(nameof(run));
        }

        /// <summary>Frames a staged build takes, the completion frame included.</summary>
        internal static int FrameCount => Frames.Length;

        /// <summary>True once any step has run, until <see cref="Reset"/>.</summary>
        internal bool Started => _frame > 0 || _stepInFrame > 0;

        internal bool IsComplete => _frame >= Frames.Length;

        /// <summary>True once the <see cref="Step.ActivateRoot"/> step has run, until <see cref="Reset"/>.</summary>
        internal bool RootActive { get; private set; }

        /// <summary>Triggers, positions and the damage target are offered only after the last step, on an active root.</summary>
        internal bool InteractionReachable => IsComplete && RootActive;

        /// <summary><see cref="Advance"/> calls that ran a row, plus one per <see cref="RunToCompletion"/>, since <see cref="Reset"/>.</summary>
        internal int FramesRun { get; private set; }

        /// <summary>The step the next call runs first; after a throwing action, the step that threw.</summary>
        internal Step? PendingStep => IsComplete ? (Step?)null : Frames[_frame][_stepInFrame];

        /// <summary>Runs one frame's row. False when the build was already complete.</summary>
        internal bool Advance()
        {
            if (IsComplete)
                return false;

            FramesRun++;
            RunRow();
            return true;
        }

        /// <summary>Runs every remaining row in this call: the one-pass build.</summary>
        internal void RunToCompletion()
        {
            if (IsComplete)
                return;

            FramesRun++;
            while (!IsComplete)
                RunRow();
        }

        /// <summary>Forgets the build: the next call starts again at <see cref="Step.CreateRoot"/>.</summary>
        internal void Reset()
        {
            _frame = 0;
            _stepInFrame = 0;
            RootActive = false;
            FramesRun = 0;
        }

        // The cursor moves past a step only after its action returns, so a throwing action leaves
        // PendingStep naming it.
        private void RunRow()
        {
            Step[] row = Frames[_frame];
            while (_stepInFrame < row.Length)
            {
                Step step = row[_stepInFrame];
                _run(step);
                if (step == Step.ActivateRoot)
                    RootActive = true;
                _stepInFrame++;
            }

            _stepInFrame = 0;
            _frame++;
        }
    }
}
