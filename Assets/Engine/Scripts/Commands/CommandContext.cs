using System.Collections.Generic;
using UnityEngine;

namespace Engine.Scripts.Commands{
    /// <summary>One voxel write of a bulk edit: the cell and the voxel id it gets.</summary>
    public readonly struct VoxelWrite{
        public readonly Vector3Int Position;
        public readonly ushort Id;

        public VoxelWrite(Vector3Int position, ushort id){
            Position = position;
            Id = id;
        }
    }

    /// <summary>The world as commands see it: voxel names, and reading and setting voxels.</summary>
    public interface ICommandWorld{
        /// <summary>The base voxels by full id (package:Name), for parsing and completion.</summary>
        VoxelNameIndex Voxels{ get; }

        /// <summary>Height of the world in voxels; y runs from 0 to Height - 1.</summary>
        int Height{ get; }

        /// <summary>True once the chunk column holding the position has its voxel data.</summary>
        bool IsLoaded(Vector3Int position);

        /// <summary>
        ///     Sets one voxel the way block placing does (light and meshes follow); false when it could not, or when the
        ///     cell holds that voxel already.
        /// </summary>
        bool SetVoxel(ushort id, Vector3Int position);

        /// <summary>The voxel in a cell; false when its chunk is not loaded or y is outside the world.</summary>
        bool TryGetVoxel(Vector3Int position, out ushort id);

        /// <summary>
        ///     Sets many voxels at once, e.g. a fill: light is worked out again per chunk instead of per voxel. Cells
        ///     whose chunk is not loaded are skipped; returns the number of cells that changed (a cell that holds its
        ///     voxel already does not count).
        /// </summary>
        int SetVoxels(IReadOnlyList<VoxelWrite> writes);

        /// <summary>
        ///     Writes voxels for an edit that runs over several frames: nothing is remeshed or lit again until
        ///     <see cref="RefreshVoxels" />. Cells whose chunk is not loaded are skipped; returns the number of cells that
        ///     changed.
        /// </summary>
        int WriteVoxels(IReadOnlyList<VoxelWrite> writes);

        /// <summary>After <see cref="WriteVoxels" />: remeshes and lights again the loaded chunks of the box.</summary>
        void RefreshVoxels(Vector3Int min, Vector3Int max);
    }

    /// <summary>
    ///     Finding places in the generated world without generating chunks: implemented by
    ///     worlds that can (the density generator); <see cref="LocateCommand" /> looks for it on the world.
    /// </summary>
    public interface ICommandLocator{
        /// <summary>What can be found: the world's biome names, and "peak".</summary>
        IReadOnlyList<string> LocateTargets{ get; }

        /// <summary>
        ///     The nearest place of <paramref name="target" /> to <paramref name="from" />: x and z of the column, y one
        ///     block above its top terrain voxel. False with <paramref name="error" /> when there is none.
        /// </summary>
        bool Locate(string target, Vector3 from, out Vector3Int position, out string error);

        /// <summary>
        ///     Up to <paramref name="count" /> places of <paramref name="target" />, nearest first, as
        ///     <see cref="Locate(string,Vector3,out Vector3Int,out string)" /> gives them; places of an area target (a
        ///     biome, a river) lie at least <see cref="LocateCommand.Separation" /> blocks apart. False with
        ///     <paramref name="error" /> when there is none.
        /// </summary>
        bool Locate(string target, Vector3 from, int count, List<Vector3Int> into, out string error);
    }

    /// <summary>What the world generator says about one column, for <c>where</c>.</summary>
    public struct CommandColumnInfo{
        /// <summary>The biome name; null when unknown.</summary>
        public string Biome;

        /// <summary>The top terrain voxel the generator puts there; -1 when unknown.</summary>
        public int Top;

        /// <summary>The geological province; null when the generator has none.</summary>
        public string Province;

        /// <summary>The climate values T, F, C, E, W; null when unknown.</summary>
        public float[] Climate;
    }

    /// <summary>A world that can say what the generator put at a column, and its seed.</summary>
    public interface ICommandWorldInfo{
        /// <summary>The world seed; marks are kept per seed.</summary>
        int Seed{ get; }

        /// <summary>The generator's view of column (<paramref name="x" />, <paramref name="z" />); false when it cannot say.</summary>
        bool TryGetColumn(int x, int z, out CommandColumnInfo info);
    }

    /// <summary>A world that can be built again: from the generator, or at another draw distance.</summary>
    public interface ICommandWorldControl{
        /// <summary>The draw distance in chunks.</summary>
        int DrawDistance{ get; }

        int MinDrawDistance{ get; }
        int MaxDrawDistance{ get; }

        /// <summary>Builds the world again at the distance; false when nothing was rebuilt.</summary>
        bool SetDrawDistance(int chunks);

        /// <summary>Builds every chunk again from the generator; edits are lost. False when the world cannot.</summary>
        bool Regenerate();
    }

    /// <summary>The day-night clock.</summary>
    public interface ICommandClock{
        /// <summary>Hours, 0 to 24.</summary>
        float TimeOfDay{ get; set; }

        /// <summary>The clock stands still.</summary>
        bool Frozen{ get; set; }
    }

    /// <summary>The player's movement modes and fly speed.</summary>
    public interface ICommandMovement{
        /// <summary>The mode names <see cref="TrySetMode" /> takes, e.g. walk, fly, spectator.</summary>
        IReadOnlyList<string> Modes{ get; }

        /// <summary>The current mode, one of <see cref="Modes" />.</summary>
        string Mode{ get; }

        bool TrySetMode(string mode);

        /// <summary>Blocks per second flying and in spectator mode.</summary>
        float FlySpeed{ get; }

        float SpectatorSpeed{ get; }

        /// <summary>Sets the fly and the spectator speed.</summary>
        void SetSpeed(float blocksPerSecond);

        /// <summary>Back to the speeds the player started with.</summary>
        void ResetSpeed();
    }

    /// <summary>The player's blocks: puts one into the hotbar.</summary>
    public interface ICommandInventory{
        /// <summary>
        ///     Selects the hotbar slot that holds the voxel, or puts it into the selected slot. Returns the slot
        ///     number (1–9), or -1 with <paramref name="error" />.
        /// </summary>
        int Give(ushort id, out string error);
    }

    /// <summary>Text the console keeps between runs (history, marks).</summary>
    public interface ICommandStorage{
        /// <summary>The saved text, null when there is none.</summary>
        string Load(string key);

        void Save(string key, string value);
    }

    /// <summary>The player as commands see it.</summary>
    public interface ICommandPlayer{
        /// <summary>The player's feet in world space; "~" coordinates are relative to it.</summary>
        Vector3 Position{ get; }

        /// <summary>Moves the player's feet to the position.</summary>
        void Teleport(Vector3 feet);
    }

    /// <summary>
    ///     What a command runs against: the registry it came from, the console it writes to, and the world and player
    ///     (either may be missing, e.g. before the world exists or in tests). Further services (clock, inventory, …)
    ///     come from <see cref="Get{T}" />.
    /// </summary>
    public sealed class CommandContext{
        public CommandContext(CommandRegistry registry, CommandConsole console, ICommandWorld world, ICommandPlayer player){
            Registry = registry;
            Console = console;
            World = world;
            Player = player;
        }

        public CommandRegistry Registry{ get; }
        public CommandConsole Console{ get; }
        public ICommandWorld World{ get; }
        public ICommandPlayer Player{ get; }

        /// <summary>Where "~" points: the player's feet, the world origin without a player.</summary>
        public Vector3 Origin => Player?.Position ?? Vector3.zero;

        /// <summary>
        ///     A service of type <typeparamref name="T" />: the console's own (<see cref="CommandConsole.SetService{T}" />),
        ///     else the world or the player when they implement it; null when there is none.
        /// </summary>
        public T Get<T>() where T : class{
            return Console?.GetService<T>() ?? World as T ?? Player as T;
        }

        /// <summary>Writes an info line to the console.</summary>
        public void Print(string text){
            Console?.Print(text);
        }

        /// <summary>Teleports the player and keeps where it was for <c>back</c>.</summary>
        public void Teleport(Vector3 feet){
            if (Player == null) return;
            if (Console != null) Console.BackPosition = Player.Position;
            Player.Teleport(feet);
        }
    }
}
