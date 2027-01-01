using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Engine.Scripts.Utils.Logger;
using Engine.Scripts.VoxelConfig;
using Engine.Scripts.VoxelConfig.Data.Voxel;
using Engine.Scripts.VoxelConfig.Registry;
using Unity.Collections;
using UnityEngine;
using VoxelAsset = Engine.Scripts.VoxelConfig.Data.Voxel.Voxel;

namespace Engine.Scripts.World.Saves{
    /// <summary>
    ///     <c>voxels.json</c>: every voxel a saved world ever had on the disk, so that it is known at the start which of them this
    ///     version does not have (DEC-1352). It only grows, and nothing depends on it: the chunks have their own names, and a list
    ///     that is missing or damaged is made again as chunks are read and written. Written before the region file that has a new
    ///     name; when that does not work the region is written all the same.
    /// </summary>
    internal sealed class WorldVoxels{
        internal const string FileName = "voxels.json";

        private const int Format = 1;
        private const int PauseMs = 10000; // after a write that failed

        [Serializable]
        private sealed class Content{
            public int format = Format;
            public Voxel[] voxels;
        }

        [Serializable]
        private struct Voxel{
            public string name;
            public int orientation, layers, inLiquid;
        }

        private readonly string _path;
        private readonly HashSet<VoxelKey> _keys = new(); // also the lock
        private bool _read;  // what the file has is in _keys; before that it is not written, or names would be lost
        private bool _newer; // the file is of a newer version: it stays as it is
        private bool _damaged, _changed, _failed;
        private int _failedAt;

        internal WorldVoxels(string worldFolder){
            _path = Path.Combine(worldFolder, FileName);
            Read();
        }

        internal int Count{
            get{
                lock (_keys) return _keys.Count;
            }
        }

        private void Read(){
            try{
                ReadResult result = SafeFile.Read(_path, Parse, out Content content, out _damaged);
                if (content != null)
                    lock (_keys)
                        foreach (Voxel voxel in content.voxels)
                            if (VoxelNames.TryMake(voxel.name, out FixedString32Bytes name) && !name.IsEmpty)
                                _keys.Add(new VoxelKey{ Name = name, Orientation = (byte)voxel.orientation, Layers = (byte)voxel.layers, InLiquid = (byte)voxel.inLiquid });
                _changed |= result == ReadResult.FromBackup;
                _read = true;
            }
            catch (NewerFormatException){
                _read = _newer = true;
            }
            catch (Exception e){ // whatever it is: the world opens without the list
                VoxelEngineLogger.Warn<WorldVoxels>($"{FileName} cannot be read now: {e.Message}");
            }
        }

        private static Content Parse(string json){
            Content content;
            try{
                content = JsonUtility.FromJson<Content>(json);
            }
            catch (ArgumentException e){
                throw new FormatException(e.Message, e);
            }

            if (content == null || content.format < 1) throw new FormatException("the format number is missing");
            if (content.format > Format) throw new NewerFormatException(RegionFile.Newer);
            return content.voxels == null ? throw new FormatException("the voxels are missing") : content;
        }

        /// <summary>Takes the voxels of a whole chunk in. Never throws.</summary>
        internal void Add(in PackedChunk chunk){
            try{
                lock (_keys) _changed |= chunk.AddKeys(_keys);
            }
            catch (OutOfMemoryException){ // a name less; the chunk goes its way
                _changed = true; // some of them may be in
            }
        }

        /// <summary>
        ///     Writes the list when it has something new; the world's folder is there. Never throws, and after a failure
        ///     tries again only after a while, unless it is the <paramref name="last" /> chance.
        /// </summary>
        internal void Write(bool last = false){
            if (!_changed || _newer || (_failed && !last && unchecked(Environment.TickCount - _failedAt) < PauseMs)) return;
            try{
                if (!_read) Read();
                if (!_read) throw new IOException("it has names that are not known here");
                if (_newer) return;
                Content content = new();
                lock (_keys)
                    content.voxels = _keys.Select(key => new Voxel{ name = key.Name.ToString(), orientation = key.Orientation, layers = key.Layers, inLiquid = key.InLiquid }).ToArray();
                byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(JsonUtility.ToJson(content));
                SafeFile.Write(_path, bytes, bytes.Length, _damaged);
                _changed = _damaged = _failed = false;
            }
            catch (Exception e){ // whatever it is: the chunks come first
                _failed = true;
                _failedAt = Environment.TickCount;
                VoxelEngineLogger.Warn<WorldVoxels>($"{FileName} could not be written, the chunks are written all the same: {e.Message}");
            }
        }

        /// <summary>
        ///     The names that no voxel package has, and that <see cref="VoxelRenames" /> leads to none either, in order. Works without a
        ///     world. A turn or a height that a voxel no longer has is not seen here; that takes the registry.
        /// </summary>
        internal string[] MissingFromPackages(){
            HashSet<string> known = new(){ "std:air" };
            foreach ((FixedString32Bytes prefix, VoxelDataPackage package) in VoxelPackages.Find())
                foreach (VoxelAsset voxel in package.voxel)
                    if (voxel) known.Add($"{prefix}:{voxel.name}");
            foreach ((FixedString32Bytes from, FixedString32Bytes to) in VoxelRenames.All)
                if (known.Contains(to.ToString())) known.Add(from.ToString());
            lock (_keys)
                return _keys.Select(key => key.Name.ToString()).Where(name => !known.Contains(name)).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }

        /// <summary>The names of the voxels that <paramref name="names" /> does not have, or not with a turn or height they had, in order.</summary>
        internal string[] Missing(ChunkNames names){
            lock (_keys)
                return _keys.Where(key => !names.Ids.ContainsKey(key)).Select(key => key.Name.ToString()).Distinct().OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }
    }
}
