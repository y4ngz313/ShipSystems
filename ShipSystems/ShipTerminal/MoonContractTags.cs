using Y4NGZCore.Modules.Objectives;

namespace Y4NGZCompany.ShipSystems.ShipTerminal
{
    internal static class MoonContractTags
    {
        internal static bool TryGet(int levelId, int routeIndex, out MoonAssignmentPresentation presentation)
        {
            if (levelId >= 0 && MoonAssignments.TryGetByLevelId(levelId, out presentation) && presentation.HasContent)
                return true;
            if (routeIndex >= 0 && MoonAssignments.TryGetByLevelIndex(routeIndex, out presentation) && presentation.HasContent)
                return true;

            presentation = default;
            return false;
        }

        internal static string ShortTag(int levelId, int routeIndex)
        {
            return TryGet(levelId, routeIndex, out MoonAssignmentPresentation presentation)
                ? ShortTag(presentation)
                : string.Empty;
        }

        internal static string ShortTag(MoonAssignmentPresentation presentation)
        {
            string shortName = presentation.ShortName.Trim();
            return shortName.Length > 0 ? shortName : presentation.DisplayName.Trim();
        }
    }
}
