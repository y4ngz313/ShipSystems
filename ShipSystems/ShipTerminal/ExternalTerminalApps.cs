using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;

using Y4NGZCompany.Bootstrap;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    /// <summary>
    /// Reads the terminal mods that take the screen over, at runtime. Interactive Terminal API
    /// (ITAPI, <c>WhiteSpike.InteractiveTerminalAPI</c>): which commands open an app (Lategame
    /// Upgrades' <c>lategame</c>, <c>lgu</c>, ...) and whether an app owns the screen. OpenLib
    /// (<c>darmuh.OpenLib</c>): whether one of its interactive menus (darmuh's More, MoonsPlus,
    /// StorePlus) is active; those open from a command a moment after the submit resolves. No
    /// assembly reference and no <c>BepInDependency</c>: the first call comes from the terminal (its
    /// start, its idle screen or a session), long after the chainloader has loaded every plugin, so
    /// load order never matters.
    /// Absent, unloaded or unbindable reads as "no apps": an empty command list,
    /// <see cref="ContainsApplication"/> false and <see cref="IsAppOpen"/> false.
    /// </summary>
    internal static class ExternalTerminalApps
    {
        internal const string InteractiveTerminalApiGuid = "WhiteSpike.InteractiveTerminalAPI";
        internal const string OpenLibGuid = "darmuh.OpenLib";
        private const string ManagerTypeName = "InteractiveTerminalAPI.UI.InteractiveTerminalManager";
        private const string OpenLibMenusTypeName = "OpenLib.InteractiveMenus.MenusContainer";
        private const string OpenLibMenuActiveMethod = "AnyOpenLibMenuActive";

        private static bool _resolved;
        private static Func<bool> _beingUsed;
        private static Func<string, bool> _containsApplication;
        private static FieldInfo _registeredApplications;
        private static Func<bool> _openLibMenuActive;

        /// <summary>
        /// True while an ITAPI app owns the terminal (<c>InteractiveTerminalManager.Instance</c> is set
        /// from the manager's Start until its OnDestroy) or an OpenLib menu is active
        /// (<c>MenusContainer.AnyOpenLibMenuActive</c>: its BetterMenu and legacy InteractiveMenu
        /// lists, never ITAPI). Polled every frame of an external-app handoff and of the watch after
        /// a submit: bound delegate calls, nothing allocated here.
        /// </summary>
        internal static bool IsAppOpen()
        {
            Resolve();
            return IsInteractiveTerminalAppOpen() || IsOpenLibMenuActive();
        }

        private static bool IsInteractiveTerminalAppOpen()
        {
            if (_beingUsed == null)
                return false;

            try
            {
                return _beingUsed();
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A check that throws is dropped, so a broken OpenLib never throws every frame.</summary>
        private static bool IsOpenLibMenuActive()
        {
            if (_openLibMenuActive == null)
                return false;

            try
            {
                return _openLibMenuActive();
            }
            catch (Exception e)
            {
                _openLibMenuActive = null;
                TerminalBootstrap.Log?.LogWarning(
                    $"[Terminal] OpenLib's menu check failed ({e.Message}); the custom terminal treats OpenLib as absent.");
                return false;
            }
        }

        /// <summary>
        /// Whether ITAPI will open an app for this exact submitted text: the same question its
        /// ParsePlayerSentence postfix asks of the same untrimmed suffix.
        /// </summary>
        internal static bool ContainsApplication(string command)
        {
            Resolve();
            if (_containsApplication == null || string.IsNullOrEmpty(command))
                return false;

            try
            {
                return _containsApplication(command);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Replaces the caller's list with ITAPI's registered app commands.</summary>
        internal static void Commands(List<string> commands)
        {
            commands.Clear();
            Resolve();
            if (_registeredApplications == null)
                return;

            try
            {
                if (!(_registeredApplications.GetValue(null) is IDictionary registered))
                    return;

                foreach (object key in registered.Keys)
                {
                    if (key is string command)
                        commands.Add(command);
                }
            }
            catch (Exception e)
            {
                TerminalBootstrap.Log?.LogWarning($"[Terminal] Could not read Interactive Terminal API commands: {e.Message}");
                commands.Clear();
            }
        }

        private static void Resolve()
        {
            if (_resolved)
                return;

            _resolved = true;
            ResolveInteractiveTerminalApi();
            ResolveOpenLib();
        }

        private static void ResolveInteractiveTerminalApi()
        {
            if (!Chainloader.PluginInfos.TryGetValue(InteractiveTerminalApiGuid, out BepInEx.PluginInfo plugin))
                return;

            try
            {
                if (plugin == null || plugin.Instance == null)
                    throw new InvalidOperationException("the plugin is listed but not loaded");

                Type manager = plugin.Instance.GetType().Assembly.GetType(ManagerTypeName, throwOnError: true);
                MethodInfo beingUsed = manager.GetMethod(
                    "InteractiveTerminalBeingUsed", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                MethodInfo containsApplication = manager.GetMethod(
                    "ContainsApplication", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                FieldInfo registered = manager.GetField(
                    "registeredApplications", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                if (beingUsed == null || containsApplication == null || registered == null)
                    throw new MissingMemberException(ManagerTypeName, "InteractiveTerminalBeingUsed/ContainsApplication/registeredApplications");
                if (!typeof(IDictionary).IsAssignableFrom(registered.FieldType))
                    throw new InvalidCastException("registeredApplications is not a dictionary");

                _beingUsed = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), beingUsed);
                _containsApplication = (Func<string, bool>)Delegate.CreateDelegate(typeof(Func<string, bool>), containsApplication);
                _registeredApplications = registered;
            }
            catch (Exception e)
            {
                _beingUsed = null;
                _containsApplication = null;
                _registeredApplications = null;
                TerminalBootstrap.Log?.LogWarning(
                    $"[Terminal] Interactive Terminal API found but not bound ({e.Message}); the custom terminal treats it as absent.");
            }
        }

        private static void ResolveOpenLib()
        {
            if (!Chainloader.PluginInfos.TryGetValue(OpenLibGuid, out BepInEx.PluginInfo plugin))
                return;

            try
            {
                if (plugin == null || plugin.Instance == null)
                    throw new InvalidOperationException("the plugin is listed but not loaded");

                Type menus = plugin.Instance.GetType().Assembly.GetType(OpenLibMenusTypeName, throwOnError: true);
                MethodInfo menuActive = menus.GetMethod(
                    OpenLibMenuActiveMethod, BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                if (menuActive == null)
                    throw new MissingMethodException(OpenLibMenusTypeName, OpenLibMenuActiveMethod);

                _openLibMenuActive = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), menuActive);
            }
            catch (Exception e)
            {
                _openLibMenuActive = null;
                TerminalBootstrap.Log?.LogWarning(
                    $"[Terminal] OpenLib found but its menu check is not bound ({e.Message}); the custom terminal will not hand off to OpenLib menus.");
            }
        }
    }
}
