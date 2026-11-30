using Cinemachine;
using StarterAssets;
using UnityEngine;

namespace SupermarketMotionComfort
{
    internal sealed class CameraHeight : CinemachineExtension
    {
        private const string ViewpointPath = "Viewpoint_Pivot/Viewpoint";
        internal const int Minimum = -60;
        internal const int Maximum = 25;

        internal CustomCameraController Controller;
        internal int Centimeters;
        private FirstPersonController player;
        private PlayerNetwork equipment;
        private Transform viewpoint;
        private Transform equipmentAnchor;
        private Vector3 nativePosition, writtenPosition;

        internal bool IsFirstPerson()
        {
            var local = FirstPersonController.Instance;
            if (local != player || (local && !viewpoint))
            {
                player = local;
                viewpoint = local ? local.transform.Find(ViewpointPath) : null;
                equipment = local ? local.GetComponent<PlayerNetwork>() : null;
            }
            return player && player.isActiveAndEnabled && Controller && Controller.isActiveAndEnabled &&
                !Controller.isInCameraEvent && !Controller.inEmoteEvent && !Controller.inVehicle &&
                viewpoint && Controller.cineVCamera && Controller.cineVCamera.Follow == viewpoint;
        }

        internal void UpdateEquipment()
        {
            RestoreEquipment();
            if (Centimeters == 0 || !IsFirstPerson() || !equipment || !equipment.equippedParentOBJ)
                return;

            equipmentAnchor = equipment.equippedParentOBJ.transform;
            nativePosition = equipmentAnchor.localPosition;
            Vector3 shift = Vector3.up * (Centimeters * 0.01f);
            var parent = equipmentAnchor.parent;
            writtenPosition = nativePosition + (parent ? parent.InverseTransformVector(shift) : shift);
            equipmentAnchor.localPosition = writtenPosition;
        }

        internal void RestoreEquipment()
        {
            // Crouching can update this position between frames. Keep the game's new value in that case.
            if (equipmentAnchor && equipmentAnchor.localPosition.Equals(writtenPosition))
                equipmentAnchor.localPosition = nativePosition;
            equipmentAnchor = null;
        }

        protected override void PostPipelineStageCallback(CinemachineVirtualCameraBase vcam,
            CinemachineCore.Stage stage, ref CameraState state, float deltaTime)
        {
            if (stage == CinemachineCore.Stage.Finalize && Centimeters != 0 && Controller &&
                Controller.cineVCamera == vcam && IsFirstPerson())
                state.PositionCorrection += Vector3.up * (Centimeters * 0.01f);
        }
    }
}
