namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>What the console's camera writer does to the gameplay camera this frame.</summary>
    internal enum TurretConsoleCameraAction : byte
    {
        /// <summary>Leave the gameplay camera alone.</summary>
        None = 0,

        /// <summary>Write the head-to-anchor pose at <see cref="TurretConsoleCameraBlend.Weight"/>.</summary>
        Blend = 1,

        /// <summary>The blend ended: put the camera back on its head pose once, then stop touching it.</summary>
        Restore = 2,
    }

    /// <summary>
    /// #1560 S7a2: the weight of the gameplay camera's blend from the player's head pose (0) to the
    /// console's operator anchor (1). It eases toward 1 at the terminal lock rate while focused and
    /// back toward 0 after unfocus. It ends (<see cref="TurretConsoleCameraAction.Restore"/>) only
    /// after unfocus, once the weight drops to <see cref="EndWeight"/>, or at once through
    /// <see cref="End"/>. A re-focus during the return blend continues from the current weight.
    /// </summary>
    internal sealed class TurretConsoleCameraBlend
    {
        internal const float EndWeight = 0.001f;

        internal float Weight { get; private set; }

        /// <summary>The camera is being written: from the first focused step until the blend ends.</summary>
        internal bool Active { get; private set; }

        internal TurretConsoleCameraAction Step(bool focused, float dt)
        {
            if (focused)
            {
                Active = true;
                Weight = TurretConsoleRules.Ease(Weight, 1f, TurretConsoleRules.PoseEaseRate, dt);
                return TurretConsoleCameraAction.Blend;
            }

            if (!Active)
                return TurretConsoleCameraAction.None;

            Weight = TurretConsoleRules.Ease(Weight, 0f, TurretConsoleRules.PoseEaseRate, dt);
            return Weight > EndWeight ? TurretConsoleCameraAction.Blend : End();
        }

        /// <summary>Ends the blend now; Restore once when it was running, None otherwise.</summary>
        internal TurretConsoleCameraAction End()
        {
            if (!Active)
                return TurretConsoleCameraAction.None;

            Active = false;
            Weight = 0f;
            return TurretConsoleCameraAction.Restore;
        }
    }
}
