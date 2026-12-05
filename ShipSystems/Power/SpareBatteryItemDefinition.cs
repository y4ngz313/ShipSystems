using System;
using UnityEngine;

namespace Y4NGZCompany.ShipSystems.Power
{
    internal static class SpareBatteryItemDefinition
    {
        internal const string ItemName = "Spare Battery";

        internal static void Apply(Item item, Sprite icon, float groundVerticalOffset, Vector3 visualLocalPosition)
        {
            item.itemName = ItemName;
            item.twoHanded = true;
            item.twoHandedAnimation = true;
            item.canBeGrabbedBeforeGameStart = true;
            item.disallowUtilitySlot = true;
            item.weight = 1.16f;
            item.itemSpawnsOnGround = true;
            item.isConductiveMetal = true;
            item.isScrap = false;
            item.creditsWorth = 0;
            item.minValue = 0;
            item.maxValue = 0;
            item.requiresBattery = false;
            item.batteryUsage = 0f;
            item.automaticallySetUsingPower = false;
            item.grabAnimationTime = 0.45f;
            item.syncGrabFunction = true;
            item.syncUseFunction = true;
            item.syncDiscardFunction = true;
            item.syncInteractLRFunction = true;
            item.itemIcon = icon;
            item.toolTips = Array.Empty<string>();
            item.verticalOffset = groundVerticalOffset;
            item.floorYOffset = 0;
            item.allowDroppingAheadOfPlayer = true;
            item.restingRotation = Vector3.zero;
            item.rotationOffset = Vector3.zero;
            item.positionOffset = HeldPositionOffset(item.rotationOffset, visualLocalPosition);
            item.meshOffset = false;
            item.canBeInspected = true;
        }

        /// <summary>
        /// Vanilla GrabbableObject.LateUpdate sets root = holder.position + holder.rotation * positionOffset
        /// and rotation = holder.rotation * Euler(rotationOffset). This puts the cell's pivot on the hand
        /// holder while the ground pose (verticalOffset + the visual's floor offset) is unchanged.
        /// </summary>
        internal static Vector3 HeldPositionOffset(Vector3 rotationOffset, Vector3 visualLocalPosition)
        {
            return -(Quaternion.Euler(rotationOffset) * visualLocalPosition);
        }
    }
}
