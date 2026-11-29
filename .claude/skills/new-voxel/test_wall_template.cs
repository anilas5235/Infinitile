// In-game test wall for a voxel batch (new-voxel skill). Copy this file to your notes folder, edit the three arrays,
// then in Play mode run it from the Bash tool (inline code, never a file-based eval):
//     unity cmd eval --result-only -- "$(cat test_wall.cs)"
// Teleport near (X0, Y0, Z) first and wait ~20 s for the chunks, then look from z = Z - 24 towards +z (yaw 0, pitch 0),
// plus one shot from above (pitch ~35) for the top faces. The wall floats 30-40 blocks above the ground so nothing is
// buried. Based on the strata batch's scripts (notes strata-voxels-2026-11-29/ingame/). Up to ~200 SetVoxel calls per
// eval ran fine; split bigger walls into several files.
// The result line names every id that was not found (a typo returns "missing: ...", it does not throw).
var w = Engine.Scripts.World.VoxelWorld.Instance; var ix = new Engine.Scripts.Commands.VoxelWorldCommands().Voxels; var miss = "";
System.Func<string, ushort> V = s => { ushort id; string nm; if (!ix.TryGet("std:" + s, out id, out nm)) { miss += s + " "; return 0; } return id; };
int X0 = -133, Y0 = 176, Z = -100; int n = 0;
System.Action<string, int, int> P = (s, x, y) => { if (w.SetVoxel(V(s), new UnityEngine.Vector3Int(x, y, Z), true)) n++; };

// 1. Each new voxel as a 3-row layer in its host rock: 4 wide, 2 host / 3 new / 2 host rows.
string[,] pairs = { { "Limestone", "Stone" }, { "Chalk", "Clay" } };  // { new, host }
for (int p = 0; p < pairs.GetLength(0); p++) { int x0 = X0 + 3 + p * 5; for (int dx = 0; dx < 4; dx++) for (int r = 0; r < 7; r++) P(r >= 2 && r < 5 ? pairs[p, 0] : pairs[p, 1], x0 + dx, Y0 - 4 - r); }

// 2. The family row: the new blocks next to every existing block they could be mixed up with (2x2 each). For a white,
//    every white; use compare_tiles.py --similar to pick the rest.
string[] family = { "Chalk", "Calcite", "Marble", "TerracottaWhite", "Diorite", "Snow" };
for (int i = 0; i < family.Length; i++) for (int dx = 0; dx < 2; dx++) for (int r = 0; r < 2; r++) P(family[i], X0 + 3 + i * 3 + dx, Y0 - 13 - r);

// 3. One block of every new voxel in a row, two apart.
string[] all = { "Limestone", "Chalk" };
for (int i = 0; i < all.Length; i++) P(all[i], X0 + i * 2, Y0);
return "set " + n + " missing: " + miss;
