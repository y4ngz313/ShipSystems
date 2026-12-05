namespace Y4NGZCompany.ShipSystems.Layout
{
    internal static class RefitLayoutRules
    {
        public static bool IsRefitDue(
            ShipLayoutType applied,
            ShipLayoutType target,
            ShipLayoutType failedTarget)
        {
            if (target == ShipLayoutType.Vanilla || target == applied || target == failedTarget)
                return false;

            bool appliedWider = applied == ShipLayoutType.Wider || applied == ShipLayoutType.WiderAndTwoStory;
            bool targetWider = target == ShipLayoutType.Wider || target == ShipLayoutType.WiderAndTwoStory;
            bool appliedTwoStory = applied == ShipLayoutType.TwoStory || applied == ShipLayoutType.WiderAndTwoStory;
            bool targetTwoStory = target == ShipLayoutType.TwoStory || target == ShipLayoutType.WiderAndTwoStory;
            return (!appliedWider || targetWider) && (!appliedTwoStory || targetTwoStory);
        }
    }
}
