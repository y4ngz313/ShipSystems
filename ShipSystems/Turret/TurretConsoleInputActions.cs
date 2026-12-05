using LethalCompanyInputUtils.Api;
using LethalCompanyInputUtils.BindingPathEnums;
using UnityEngine.InputSystem;

namespace Y4NGZCompany.ShipSystems.Turret
{
    // The turret console's rebindable gun switch, listed under Change Keybinds. The property names
    // are the saved identity of a player's rebinds; the Name is only the menu text. Neither action has
    // a gamepad default.
    internal class TurretConsoleInputActions : LcInputActions
    {
        /// <summary>The one instance, constructed in the plugin's Awake.</summary>
        internal static TurretConsoleInputActions Instance { get; set; }

        [InputAction(KeyboardControl.LeftArrow, Name = "Turret Previous Gun")]
        public InputAction SelectPreviousGun { get; set; }

        [InputAction(KeyboardControl.RightArrow, Name = "Turret Next Gun")]
        public InputAction SelectNextGun { get; set; }
    }
}
