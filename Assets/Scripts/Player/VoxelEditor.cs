using System;
using System.Collections.Generic;
using Engine.Scripts.Render;
using Engine.Scripts.Utils;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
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
        /// <summary>How far the player reaches to break, place and pick voxels, in metres.</summary>
        public const float Reach = 5f;

        /// <summary>
        ///     Seconds from one broken voxel to the next while the break button is held, and from the first to the second: a slow
        ///     click still breaks one.
        /// </summary>
        public const float BreakInterval = 0.15f, FirstBreakInterval = 0.25f;

        /// <summary>Seconds from one placed voxel to the next while the place button is held.</summary>
        public const float PlaceInterval = 0.2f;

        /// <summary>
        ///     Currently selected voxel ID that will be placed in placement mode; always a base voxel, turned on
        ///     placement to face the way it was placed. 0 when nothing is selected (an empty hotbar slot): placing
        ///     does nothing then.
        /// </summary>
        public ushort voxelId = 1;

        /// <summary>Shader of the frame drawn around the targeted voxel (Hidden/Engine/TargetOutline).</summary>
        [SerializeField] private Shader outlineShader;

        /// <summary>Colour of the frame around the targeted voxel; alpha is its opacity.</summary>
        public Color outlineColor = new(0f, 0f, 0f, 0.7f);

        /// <summary>Width of the frame's lines in pixels at 1080 screen lines (scaled with the screen height).</summary>
        [Range(0.5f, 6f)] public float outlineWidth = 3f;

        private Camera _camera;
        private PlayerBody _body;
        private InputAction _attackAction, _placeAction;
        private Material _outlineMaterial;
        private Mesh _outlineMesh;
        private PlantEdit _edit;

        private readonly HeldButton _break = new(BreakInterval, FirstBreakInterval), _place = new(PlaceInterval);

        // The held break button took a plant (or another loose piece) first and leaves the blocks behind it alone
        private bool _breaksPlants;

        // How far the frame stands off the targeted box, in blocks
        private const float OutlinePad = 0.002f;

        private static readonly int OutlineColorId = Shader.PropertyToID("_Color");
        private static readonly int OutlineWidthId = Shader.PropertyToID("_Width");
        private static readonly int OutlineStillId = Shader.PropertyToID("_StillCorners");

        /// <summary>The break button is held.</summary>
        public bool Breaking => _break.Held;

        /// <summary>The place button is held.</summary>
        public bool Placing => _place.Held;

        private void Update(){
            double now = Time.timeAsDouble;
            if (_break.Due(now)) _break.Tried(TryBreak(), now, Time.deltaTime);
            else if (_place.Due(now)) _place.Tried(TryPlace(), now, Time.deltaTime);
        }

        /// <summary>Breaks the voxel the player looks at; false when there is none this press may take.</summary>
        private bool TryBreak(){
            if (!TryGetLookedAt(out VoxelHit hit) || IsUnbreakable(hit.Id)) return false;
            VoxelPlantTable plants = DataImporter.Instance.VoxelRegistry.Plants;
            bool plant = plants != null && plants.SupportOf(hit.Id) != VoxelSupport.None;
            if (_break.Acted && _breaksPlants && !plant) return false;
            _edit ??= VoxelWorld.Instance.CreatePlantEdit();
            _edit.Clear();
            _edit.Break(hit.Cell);
            IReadOnlyList<(int3 position, ushort id)> writes = _edit.Writes;
            BreakCrumbs crumbs = VoxelWorldRenderer.Instance ? VoxelWorldRenderer.Instance.Crumbs : null;
            crumbs?.Note(writes, _camera.transform.position);
            if (VoxelWorld.Instance.SetVoxels(writes) == 0) return false;
            crumbs?.Throw(_break.Acted);
            if (!_break.Acted) _breaksPlants = plant;
            return true;
        }

        /// <summary>Places the selected voxel where the player looks; false when it cannot go there.</summary>
        private bool TryPlace(){
            if (voxelId == 0 || !VoxelWorld.Instance || !_camera || !PlanPlace(out int3 _)) return false;
            // Not into the player
            return (!_body || _body.AllowsPlacing(_edit.Writes)) && VoxelWorld.Instance.SetVoxels(_edit.Writes) > 0;
        }

        /// <summary>Works out in <see cref="_edit" /> what placing the voxel changes; false when it cannot be placed.</summary>
        private bool PlanPlace(out int3 cell){
            _edit ??= VoxelWorld.Instance.CreatePlantEdit();
            _edit.Clear();
            if (TryGetSurface(out cell)) return _edit.PlaceAt(voxelId, cell);
            if (Floats()) return false;
            Transform view = _camera.transform;
            // One press adds one piece to a plant, however long it is held
            return TryGetLookedAt(out VoxelHit hit) && _edit.Place(voxelId, hit.Id, hit.Cell, hit.Normal, hit.Point,
                view.forward, !_place.Acted, out cell);
        }

        /// <summary>The selected voxel floats on a liquid (a lily pad).</summary>
        private bool Floats(){
            return voxelId != 0 && DataImporter.Instance &&
                   DataImporter.Instance.VoxelRegistry?.Plants?.SupportOf(voxelId) == VoxelSupport.Liquid;
        }

        /// <summary>The cell on the water where the selected voxel would go; false when it does not float or sees no water.</summary>
        private bool TryGetSurface(out int3 cell){
            cell = default;
            if (!_camera || !VoxelWorld.Instance || !Floats()) return false;
            if (_edit == null) _edit = VoxelWorld.Instance.CreatePlantEdit();
            else _edit.Clear();
            Transform view = _camera.transform;
            return _edit.TryFindSurface(voxelId, view.position, view.forward, Reach, out cell);
        }

        private void LateUpdate(){
            bool floats = TryGetSurface(out int3 surface), sees = TryGetLookedAt(out VoxelHit hit);
            // A plant in front of the water is what a break or a pick takes
            if (floats && sees) floats = hit.Distance * _camera.transform.forward.y < surface.y - _camera.transform.position.y;
            if (!floats && !sees) return;
            if (!_outlineMaterial){
                if (!outlineShader) outlineShader = Shader.Find("Hidden/Engine/TargetOutline");
                if (!outlineShader) return;
                _outlineMaterial = new Material(outlineShader){ hideFlags = HideFlags.HideAndDontSave };
                _outlineMesh = CubeEdges();
            }

            _outlineMaterial.SetColor(OutlineColorId, outlineColor);
            _outlineMaterial.SetFloat(OutlineWidthId, outlineWidth);
            // The frame of a leaf block goes with it in the wind
            _outlineMaterial.SetFloat(OutlineStillId, floats ? 0xFFu : VoxelWorld.Instance.StillCorners(hit.Cell));
            RenderParams rp = new(_outlineMaterial){
                camera = _camera, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                receiveShadows = false
            };
            // What floats goes onto the water, where no voxel is framed: its own place there gets the frame
            if (floats){
                VoxelTarget pad = DataImporter.Instance.VoxelRegistry.TargetOf(voxelId);
                Graphics.RenderMesh(rp, _outlineMesh, 0, Matrix4x4.TRS((float3)surface + pad.Min - OutlinePad,
                    Quaternion.identity, pad.Max - pad.Min + 2f * OutlinePad));
                return;
            }

            // One frame per box of the pick shape: one for most voxels, a stair's two parts
            VoxelTargetShapes shapes = DataImporter.Instance.VoxelRegistry.TargetShapes;
            int boxes = shapes.BoxCount(hit.Id);
            float floor = hit.BoxMin.y - OutlinePad;
            for (int i = 0; i < boxes; i++){
                shapes.GetBox(hit.Id, i, out float3 boxMin, out float3 boxMax);
                Vector3 min = hit.Origin + boxMin - OutlinePad, size = boxMax - boxMin + 2f * OutlinePad;
                // A plant sunk into the ground (short grass, ferns) is framed from its cell's floor up, so the
                // bottom edges stay on the ground instead of under it
                if (min.y < floor){
                    size.y -= floor - min.y;
                    min.y = floor;
                }

                Graphics.RenderMesh(rp, _outlineMesh, 0, Matrix4x4.TRS(min, Quaternion.identity, size));
            }
        }

        private void OnDestroy(){
            if (_outlineMaterial) Destroy(_outlineMaterial);
            if (_outlineMesh) Destroy(_outlineMesh);
        }

        /// <summary>
        ///     The twelve edges of the unit cube, each a quad of four corners: two at each end, carrying the other end
        ///     and a side (−1, +1), from which the outline shader widens the edge on screen.
        /// </summary>
        internal static Mesh CubeEdges(){
            int[] ends = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7 };
            Vector3[] positions = new Vector3[48];
            Vector3[] others = new Vector3[48];
            Vector2[] sides = new Vector2[48];
            int[] triangles = new int[72];
            for (int e = 0; e < 12; e++){
                Vector3 a = Corner(ends[2 * e]), b = Corner(ends[2 * e + 1]);
                int v = 4 * e;
                // Seen from the other end the sides swap, so v0/v2 and v1/v3 lie on one side of the edge
                positions[v] = a; others[v] = b; sides[v] = new Vector2(-1f, 0f);
                positions[v + 1] = a; others[v + 1] = b; sides[v + 1] = new Vector2(1f, 0f);
                positions[v + 2] = b; others[v + 2] = a; sides[v + 2] = new Vector2(1f, 0f);
                positions[v + 3] = b; others[v + 3] = a; sides[v + 3] = new Vector2(-1f, 0f);
                int t = 6 * e;
                triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 3;
                triangles[t + 3] = v; triangles[t + 4] = v + 3; triangles[t + 5] = v + 2;
            }

            Mesh mesh = new(){ name = "TargetOutline", hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(positions);
            mesh.SetUVs(0, others);
            mesh.SetUVs(1, sides);
            mesh.SetTriangles(triangles, 0);
            // The lines widen on screen beyond the box: a little more room keeps them from being culled at the border
            mesh.bounds = new Bounds(Vector3.one * 0.5f, Vector3.one * 1.5f);
            return mesh;
        }

        private static Vector3 Corner(int i){
            return new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        }

        /// <summary>True when the voxel (or the base of a turned variant) is flagged unbreakable.</summary>
        private static bool IsUnbreakable(ushort id){
            return DataImporter.Instance.VoxelRegistry.TryGet(id, out Engine.Scripts.VoxelConfig.Data.Voxel.Voxel so) &&
                   so.unbreakable;
        }

        private void OnEnable(){
            _camera = Camera.main;
            _body = GetComponent<PlayerBody>();
            // Without these hooks a press cancelled instead of released keeps breaking or placing
            _attackAction = ButtonCancel.Hook(this, "Player/Attack", OnAttackCanceled);
            _placeAction = ButtonCancel.Hook(this, "Player/PlaceVoxel", OnPlaceCanceled);
        }

        private void OnDisable(){
            ButtonCancel.Unhook(_attackAction, OnAttackCanceled);
            ButtonCancel.Unhook(_placeAction, OnPlaceCanceled);
            _attackAction = _placeAction = null;
            // A press held into a disable (the hold after a teleport, an open console) must not act once enabled again
            ReleaseButtons();
        }

        private void OnApplicationFocus(bool hasFocus){
            if (!hasFocus) ReleaseButtons();
        }

        private void OnAttackCanceled(InputAction.CallbackContext context){
            _break.Release();
        }

        private void OnPlaceCanceled(InputAction.CallbackContext context){
            _place.Release();
        }

        /// <summary>Lets go of break and place; a press that has not acted yet is forgotten.</summary>
        public void ReleaseButtons(){
            _break.Cancel();
            _place.Cancel();
        }

        /// <summary>
        ///     Raised whenever <see cref="voxelId" /> changes (for example to update UI).
        /// </summary>
        public event Action<ushort> OnVoxelIdChanged;

        /// <summary>
        ///     Input System callback for the primary action (attack), the break button. It goes before the place button:
        ///     a held place button is let go of and has to be pressed again.
        /// </summary>
        /// <param name="value">Whether the button went down or up.</param>
        public void OnAttack(InputValue value){
            // SendMessage reaches a disabled editor too: a press only counts while it edits, a release always
            if (!value.isPressed) _break.Release();
            else if (isActiveAndEnabled){
                _break.Press();
                // Also when it has not acted yet; a click that is already over still gets its block
                if (_place.Held) _place.Cancel();
            }
        }

        /// <summary>
        ///     Input System callback to sample the voxel currently looked at and set it as the active <see cref="voxelId" />;
        ///     a turned voxel gives its base, a piece of a stacked plant the plant.
        /// </summary>
        /// <param name="value">Button state indicating whether selection is triggered.</param>
        public void OnSelectVoxel(InputValue value){
            if (!value.isPressed) return;
            if (!TryGetLookedAt(out VoxelHit hit)) return;
            SelectVoxel(DataImporter.Instance.VoxelRegistry.EntryOf(hit.Id));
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
        ///     Input System callback for the place button. A press while the break button is held does not count.
        /// </summary>
        /// <param name="value">Whether the button went down or up.</param>
        public void OnPlaceVoxel(InputValue value){
            if (!value.isPressed) _place.Release();
            else if (isActiveAndEnabled && !_break.Held) _place.Press();
        }

        /// <summary>
        ///     The voxel the player looks at within <see cref="Reach" />, the one breaking, placing and picking act on:
        ///     a voxel DDA ray against each voxel's pick shape, so plants, corals and the upper half of tall grass count;
        ///     air and liquids do not.
        /// </summary>
        /// <param name="hit">The hit voxel, its box and the face the ray entered through.</param>
        /// <returns><c>true</c> when a voxel is within reach.</returns>
        public bool TryGetLookedAt(out VoxelHit hit){
            hit = default;
            VoxelWorld world = VoxelWorld.Instance;
            VoxelRegistry registry = DataImporter.Instance ? DataImporter.Instance.VoxelRegistry : null;
            if (!_camera || !world || registry == null) return false;
            Transform view = _camera.transform;
            // A lambda that captures nothing is cached, so a cast allocates nothing. A chunk that is not loaded is air.
            return VoxelRaycast.Cast(view.position, view.forward, Reach, p => VoxelWorld.Instance.TryGetVoxel(p, out ushort id) ? id : (ushort)0,
                registry.TargetShapes, out hit);
        }
    }
}
