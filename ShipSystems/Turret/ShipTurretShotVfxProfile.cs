using System;

namespace Y4NGZCompany.ShipSystems.Turret
{
    /// <summary>Local accepted-shot presentation, independent of Unity and the host's shot rules.</summary>
    internal static class ShipTurretShotVfxProfile
    {
        internal const short SmokeCount = 24;
        internal const float SmokeEmissionDuration = 0.08f;
        internal const float SmokeLifetimeMin = 1.8f;
        internal const float SmokeLifetimeMax = 2.3f;
        internal const float SmokeSizeMin = 0.30f;
        internal const float SmokeSizeMax = 0.58f;
        internal const float SmokeSpeedMin = 0.8f;
        internal const float SmokeSpeedMax = 1.6f;
        internal const float SmokeDrag = 1.8f;
        internal const float SmokeUpwardDrift = 0.22f;
        internal const float SmokeAlphaPeakTime = 0.06f;
        internal const float SmokeOpacity = 0.64f;
        internal const float SmokeRed = 0.50f;
        internal const float SmokeGreen = 0.50f;
        internal const float SmokeBlue = 0.47f;
        internal const float SmokeGrowth = 1.6f;
        // Literal on purpose (emission 0.08 + max lifetime 2.3 + 0.1 s margin): a lifetime change must trip row R33.
        internal const float SmokeDestroyDelay = 2.48f;

        internal const short FlashCount = 24;
        internal const float FlashEmissionDuration = 0.04f;
        internal const float FlashLifetimeMin = 0.055f;
        internal const float FlashLifetimeMax = 0.095f;
        internal const float FlashSizeMin = 0.34f;
        internal const float FlashSizeMax = 0.82f;
        internal const float FlashSpeedMin = 1.8f;
        internal const float FlashSpeedMax = 4.6f;
        internal const float FlashEmissionMultiplier = 6f;
        // Literal on purpose (emission 0.04 + max lifetime 0.095 + 0.05 s margin): a lifetime change must trip row R33.
        internal const float FlashDestroyDelay = 0.185f;
        internal const float FlashLightDuration = 0.08f;
        internal const float FlashLightLumens = 1800f;
        internal const float FlashLightRange = 6f;

        // #1760 W15-A: the moving shell, a short streak of points sampled back along its arc (head first), a little wider
        // than the old 0.05 m hitscan tracer.
        internal const float ShellStreakSeconds = 0.06f;
        internal const float ShellStreakWidth = 0.08f;
        internal const int ShellStreakPoints = 4;
        // #1760 W15-A: the burst's dust impact, scaled up (size, speed, spread) from the old per-shot impact puff.
        internal const float BurstDustScale = 2.2f;

        internal const string HdrpUnlitShader = "HDRP/Unlit";
        internal const string SpritesDefaultShader = "Sprites/Default";
        internal const string LegacyAlphaBlendedShader = "Legacy Shaders/Particles/Alpha Blended";
        internal const string UnlitTransparentShader = "Unlit/Transparent";
        internal const string UnlitColorShader = "Unlit/Color";
        internal const string StandardShader = "Standard";

        // The installed game's HDRP/Unlit and legacy alpha shader are serialized; Sprites/Default
        // is always included. Unlit fallbacks cover other builds, without assuming particle shaders ship.
        private static readonly string[] ShaderCandidates =
        {
            HdrpUnlitShader,
            SpritesDefaultShader,
            LegacyAlphaBlendedShader,
            UnlitTransparentShader,
            UnlitColorShader,
            StandardShader,
        };

        /// <summary>Prefer HDRP, then the first available transparent fallback; no shader means no material.</summary>
        internal static string Resolve(Func<string, bool> available)
        {
            for (int i = 0; i < ShaderCandidates.Length; i++)
            {
                if (available(ShaderCandidates[i]))
                    return ShaderCandidates[i];
            }
            return null;
        }

        /// <summary>Normalized smoke opacity: a quick rise, then a continuous fade to exactly zero.</summary>
        internal static float SmokeAlpha(float lifetime01)
        {
            if (lifetime01 <= 0f || lifetime01 >= 1f)
                return 0f;
            return lifetime01 < SmokeAlphaPeakTime
                ? lifetime01 / SmokeAlphaPeakTime
                : (1f - lifetime01) / (1f - SmokeAlphaPeakTime);
        }

        /// <summary>Smoke expands throughout its life, reaching <c>1 + SmokeGrowth</c> (2.6) times its birth diameter.</summary>
        internal static float SmokeSizeMultiplier(float lifetime01)
        {
            float clamped = lifetime01 <= 0f ? 0f : lifetime01 >= 1f ? 1f : lifetime01;
            return 1f + SmokeGrowth * clamped;
        }
    }
}
