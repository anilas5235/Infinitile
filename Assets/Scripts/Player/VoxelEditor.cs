using System;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Registry;
using Engine.Scripts.World;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Player{
    /// <summary>
    ///     Simple in-game voxel editor that allows the player to destroy and place voxels
    ///     in the world at the point they are looking at.
    /// </summary>
    public class VoxelEditor : MonoBehaviour{
        /// <summary>
        ///     If true, destruction mode is active and targeted voxels will be removed.
        /// </summary>
        public bool destruct;

        /// <summary>How far the player reaches to break, place and pick voxels, in metres.</summary>
        public const float Reach = 5f;

        /// <summary>
        ///     If true, placement mode is active and voxels will be placed instead of removed.
        /// </summary>
        public bool place;

        /// <summary>
        ///     Currently selected voxel ID that will be placed in placement mode; always a base voxel, turned on
        ///     placement to face the way it was placed. 0 when nothing is selected (an empty hotbar slot): placing
        ///     does nothing then.
        /// </summary>
        public ushort voxelId = 1;

        /// <summary>The chunk colliders' layers: placing ignores them when it checks the cell for the player.</summary>
        public LayerMask voxelLayerMask;

        /// <summary>Shader of the frame drawn around the targeted voxel (Hidden/Engine/TargetOutline).</summary>
        [SerializeField] private Shader outlineShader;

        private Camera _camera;
        private InputAction _attackAction, _placeAction;
        private Material _outlineMaterial;
        private Mesh _outlineMesh;

        // How far the frame stands off the targeted box, in blocks
        private const float OutlinePad = 0.002f;

        private void FixedUpdate(){
            if (destruct){
                if (!TryGetLookedAt(out VoxelHit hit) || IsUnbreakable(hit.Id)) return;
                VoxelWorld.Instance.SetVoxel(VoxelPlacement.AfterBreak(DataImporter.Instance.VoxelRegistry, hit.Id),
                    ToVector(hit.Cell));
            }
            else if (place){
                if (voxelId == 0 || !TryGetLookedAt(out VoxelHit hit)) return;
                VoxelRegistry registry = DataImporter.Instance.VoxelRegistry;
                ushort id = VoxelPlacement.Resolve(registry, voxelId, (float3)hit.Normal, hit.Point,
                    _camera.transform.forward);
                int3 cell = VoxelPlacement.PlaceCell(registry, id, hit.Id, hit.Cell, hit.Normal);
                // Not into the player: every collider but the chunks' counts
                if (Physics.CheckBox((float3)cell + 0.5f, Vector3.one * 0.45f, Quaternion.identity, ~voxelLayerMask,
                        QueryTriggerInteraction.Ignore)) return;
                ushort current = VoxelWorld.Instance.GetVoxel(cell);
                if (!VoxelPlacement.CanReplace(registry, id, current)) return;
                id = VoxelPlacement.InCell(registry, id, current);
                if (id == 0) return;
                VoxelWorld.Instance.SetVoxel(id, ToVector(cell));
            }
        }

        private void LateUpdate(){
            if (!TryGetLookedAt(out VoxelHit hit)) return;
            if (!_outlineMaterial){
                if (!outlineShader) outlineShader = Shader.Find("Hidden/Engine/TargetOutline");
                if (!outlineShader) return;
                _outlineMaterial = new Material(outlineShader){ hideFlags = HideFlags.HideAndDontSave };
                _outlineMesh = CubeEdges();
            }

            Vector3 min = (float3)hit.BoxMin - OutlinePad, size = (float3)(hit.BoxMax - hit.BoxMin) + 2f * OutlinePad;
            RenderParams rp = new(_outlineMaterial){
                camera = _camera, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false
            };
            Graphics.RenderMesh(rp, _outlineMesh, 0, Matrix4x4.TRS(min, Quaternion.identity, size));
        }

        private void OnDestroy(){
            if (_outlineMaterial) Destroy(_outlineMaterial);
            if (_outlineMesh) Destroy(_outlineMesh);
        }

        /// <summary>The twelve edges of the unit cube as a line mesh.</summary>
        private static Mesh CubeEdges(){
            Vector3[] corners = new Vector3[8];
            for (int i = 0; i < 8; i++) corners[i] = new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
            int[] lines = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };
            Mesh mesh = new(){ name = "TargetOutline", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(corners);
            mesh.SetIndices(lines, MeshTopology.Lines, 0);
            mesh.bounds = new Bounds(Vector3.one * 0.5f, Vector3.one);
            return mesh;
        }

        private static Vector3Int ToVector(int3 p){
            return new Vector3Int(p.x, p.y, p.z);
        }

        /// <summary>True when the voxel (or the base of a turned variant) is flagged unbreakable.</summary>
        private static bool IsUnbreakable(ushort id){
            return DataImporter.Instance.VoxelRegistry.TryGet(id, out Engine.Scripts.VoxelConfig.Data.Voxel.Voxel so) &&
                   so.unbreakable;
        }

        private void OnEnable(){
            _camera = Camera.main;
            // PlayerInput sends a Button action's release as a message, but not its cancel (a device reset when the
            // window loses focus, the action map turned off): without this hook a cancelled press keeps breaking.
            PlayerInput input = GetComponent<PlayerInput>();
            InputActionAsset actions = input ? input.actions : null;
            _attackAction = actions ? actions.FindAction("Attack") : null;
            _placeAction = actions ? actions.FindAction("PlaceVoxel") : null;
            if (_attackAction != null) _attackAction.canceled += OnAttackCanceled;
            if (_placeAction != null) _placeAction.canceled += OnPlaceCanceled;
        }

        private void OnDisable(){
            if (_attackAction != null) _attackAction.canceled -= OnAttackCanceled;
            if (_placeAction != null) _placeAction.canceled -= OnPlaceCanceled;
            _attackAction = _placeAction = null;
            // A press held into a disable (the hold after a teleport, an open console) must not act once enabled again
            ReleaseButtons();
        }

        private void OnApplicationFocus(bool hasFocus){
            if (!hasFocus) ReleaseButtons();
        }

        private void OnAttackCanceled(InputAction.CallbackContext context){
            destruct = false;
        }

        private void OnPlaceCanceled(InputAction.CallbackContext context){
            place = false;
        }

        /// <summary>Lets go of break and place, as if both buttons were released.</summary>
        public void ReleaseButtons(){
            destruct = place = false;
        }

        /// <summary>
        ///     Raised whenever <see cref="voxelId" /> changes (for example to update UI).
        /// </summary>
        public event Action<ushort> OnVoxelIdChanged;

        /// <summary>
        ///     Input System callback for the primary action (attack) used to toggle destruction mode.
        /// </summary>
        /// <param name="value">Button state indicating whether destroy should be active.</param>
        public void OnAttack(InputValue value){
            // SendMessage reaches a disabled editor too: a press only counts while it edits, a release always
            destruct = value.isPressed && isActiveAndEnabled;
        }

        /// <summary>
        ///     Input System callback to sample the voxel currently looked at and set it as the active <see cref="voxelId" />;
        ///     a turned voxel gives its base.
        /// </summary>
        /// <param name="value">Button state indicating whether selection is triggered.</param>
        public void OnSelectVoxel(InputValue value){
            if (!value.isPressed) return;
            if (!TryGetLookedAt(out VoxelHit hit)) return;
            SelectVoxel(DataImporter.Instance.VoxelRegistry.BaseOf(hit.Id));
        }

        /// <summary>Makes <paramref name="id" /> the placed voxel (air is ignored) and raises <see cref="OnVoxelIdChanged" />.</summary>
        public void SelectVoxel(ushort id){
            if (id == 0 || id == voxelId) return;
            voxelId = id;
            OnVoxelIdChanged?.Invoke(voxelId);
        }

        /// <summary>Selects nothing (an empty hotbar slot): placing does nothing until a voxel is selected again.</summary>
        public void ClearSelection(){
            voxelId = 0;
        }

        /// <summary>
        ///     Input System callback to toggle voxel placement mode.
        /// </summary>
        /// <param name="value">Button state indicating whether placement should be active.</param>
        public void OnPlaceVoxel(InputValue value){
            place = value.isPressed && isActiveAndEnabled;
        }

        /// <summary>
        ///     The voxel the player looks at within <see cref="Reach" />, the one breaking, placing and picking act on:
        ///     a voxel DDA ray against each voxel's target box, so plants and corals count; air and liquids do not.
        /// </summary>
        /// <param name="hit">The hit voxel, its box and the face the ray entered through.</param>
        /// <returns><c>true</c> when a voxel is within reach.</returns>
        public bool TryGetLookedAt(out VoxelHit hit){
            hit = default;
            VoxelWorld world = VoxelWorld.Instance;
            VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
            if (!_camera || !world || registry == null) return false;
            Transform view = _camera.transform;
            // Lambdas that capture nothing are cached, so a cast allocates nothing
            return VoxelRaycast.Cast(view.position, view.forward, Reach, p => VoxelWorld.Instance.GetVoxel(p),
                id => DataImporter.Instance.VoxelRegistry.TargetOf(id), out hit);
        }
    }
}
