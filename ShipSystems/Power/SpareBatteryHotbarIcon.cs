using System;
using System.IO;
using UnityEngine;
using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal static class SpareBatteryHotbarIcon
    {
        internal const string FileName = "spare-battery-icon.png";

        /// <summary>
        /// The prefab build calls this once per process because _registrationAttempted gates BuildPrefab.
        /// Any assembly location that does not resolve to a directory falls to the overload's null-directory warning instead of throwing.
        /// </summary>
        internal static Sprite Load()
        {
            string directory;
            try
            {
                directory = Path.GetDirectoryName(typeof(ShipSystemsBootstrap).Assembly.Location);
            }
            catch (Exception)
            {
                // An empty or unusual location falls to the overload's single null-directory warning.
                directory = null;
            }
            return Load(directory);
        }

        internal static Sprite Load(string assemblyDirectory)
        {
            Texture2D texture = null;
            try
            {
                if (string.IsNullOrEmpty(assemblyDirectory))
                    throw new ArgumentException("Assembly directory is unavailable.", nameof(assemblyDirectory));

                string path = Path.Combine(assemblyDirectory, "Assets", "Battery", FileName);
                byte[] bytes = File.ReadAllBytes(path);
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "spare-battery-hotbar",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!texture.LoadImage(bytes))
                    throw new InvalidDataException("Invalid spare battery thumbnail");

                Sprite icon = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f), 100);
                icon.name = "spare-battery-hotbar";
                icon.hideFlags = HideFlags.HideAndDontSave;
                ShipSystemsBootstrap.Log?.LogInfo("[LGUShipSystems.SpareBattery] Loaded spare battery hotbar icon.");
                return icon;
            }
            catch (Exception ex)
            {
                if (texture != null)
                    UnityEngine.Object.Destroy(texture);
                ShipSystemsBootstrap.Log?.LogWarning("[LGUShipSystems.SpareBattery] Hotbar icon unavailable: " + ex.Message);
                return null;
            }
        }
    }
}
