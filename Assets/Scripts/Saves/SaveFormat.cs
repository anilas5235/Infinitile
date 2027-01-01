using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Engine.Scripts.Utils;
using Engine.Scripts.World.Saves;
using Player;
using Unity.Mathematics;
using UnityEngine;

namespace Saves{
    /// <summary>
    ///     <c>world.json</c>: what a world is, written last in every save. JsonUtility writes and reads it, so a field that a file
    ///     does not have gets the value of a new object.
    /// </summary>
    [Serializable]
    internal sealed class WorldFile{
        public const int Format = 1;

        [Serializable]
        internal struct Versions{
            public string created, lastSaved;
        }

        [Serializable]
        internal struct GeneratorStamp{
            public string name;
            public int generatorVersion;
            public string settingsHash;
        }

        public int format;
        public string name;
        public string id;
        public string created;
        public string lastPlayed;
        public double playTimeSeconds;
        public Versions gameVersion;
        public int seed;

        /// <summary>The seed as the player typed it; empty for a random one and in worlds of before.</summary>
        public string seedText = "";

        /// <summary>What made the world the last time it was played: land nobody changed follows the current generator.</summary>
        public GeneratorStamp generator;

        /// <summary>In hours; below 0 when the world was never played, so the game's own start time holds.</summary>
        public float timeOfDay = -1f;

        /// <summary>The block the player's feet are in at the start of the world: x, y, z; empty while none is picked.</summary>
        public int[] spawn = Array.Empty<int>();

        public bool HasSpawn => spawn is{ Length: 3 };

        /// <summary>The middle of the spawn block, where the feet go.</summary>
        public Vector3 SpawnFeet => new(spawn[0] + 0.5f, spawn[1], spawn[2] + 0.5f);

        public string ToJson(){
            return JsonUtility.ToJson(this, true);
        }

        /// <summary>Throws a <see cref="FormatException" /> for a text that is no whole world file.</summary>
        public static WorldFile Parse(string json){
            WorldFile file = SaveJson.Read<WorldFile>(json);
            SaveJson.CheckFormat(file?.format ?? 0, Format);
            // JsonUtility gives a missing seed as 0, which is another world
            if (!Regex.IsMatch(json, "\"seed\"\\s*:\\s*-?[0-9]")) throw new FormatException("the seed is missing");
            if (string.IsNullOrEmpty(file.id) || string.IsNullOrEmpty(file.generator.name)) throw new FormatException("the id or the generator is missing");
            if (string.IsNullOrEmpty(file.name)) file.name = "World";
            if (!SaveJson.IsNumber(file.timeOfDay)) file.timeOfDay = -1f;
            if (double.IsNaN(file.playTimeSeconds) || double.IsInfinity(file.playTimeSeconds) || file.playTimeSeconds < 0) file.playTimeSeconds = 0;
            return file;
        }
    }

    /// <summary>
    ///     <c>player.json</c>: where the player is and how it moves. The place is the feet, as the chunk's number and the rest
    ///     inside the chunk, so it stays exact far out.
    /// </summary>
    [Serializable]
    internal sealed class PlayerFile{
        public const int Format = 1;

        public int format = Format;
        public int[] chunk;
        public float[] position;
        public float yaw;
        public float pitch;
        public string mode;

        public static PlayerFile From(in PlayerPose pose){
            int2 chunk = (int2)math.floor(new float2(pose.Feet.x, pose.Feet.z) / Size);
            return new PlayerFile{
                chunk = new[]{ chunk.x, chunk.y },
                position = new[]{ pose.Feet.x - chunk.x * Size.x, pose.Feet.y, pose.Feet.z - chunk.y * Size.y },
                yaw = pose.Yaw,
                pitch = pose.Pitch,
                mode = pose.Mode.ToString()
            };
        }

        private static float2 Size => new(VoxelConstants.ChunkWidth, VoxelConstants.ChunkDepth);

        public PlayerPose Pose => new(){
            Feet = new Vector3(chunk[0] * Size.x + position[0], position[1], chunk[1] * Size.y + position[2]),
            Yaw = yaw,
            Pitch = pitch,
            Mode = Enum.TryParse(mode, out PlayerControllerManager.MovementMode known) && known != PlayerControllerManager.MovementMode.None &&
                   Enum.IsDefined(typeof(PlayerControllerManager.MovementMode), known)
                ? known
                : PlayerControllerManager.MovementMode.Walking
        };

        public string ToJson(){
            return JsonUtility.ToJson(this, true);
        }

        /// <summary>Throws a <see cref="FormatException" /> for a text that is no whole player file.</summary>
        public static PlayerFile Parse(string json){
            PlayerFile file = SaveJson.Read<PlayerFile>(json);
            SaveJson.CheckFormat(file?.format ?? 0, Format);
            if (file.chunk is not{ Length: 2 } || file.position is not{ Length: 3 }) throw new FormatException("the position is missing");
            foreach (float value in file.position)
                if (!SaveJson.IsNumber(value)) throw new FormatException("the position is no number");
            if (!SaveJson.IsNumber(file.yaw)) file.yaw = 0f;
            if (!SaveJson.IsNumber(file.pitch)) file.pitch = 0f;
            return file;
        }
    }

    /// <summary>What the files have in common.</summary>
    internal static class SaveJson{
        private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        public static T Read<T>(string json) where T : class{
            try{
                return JsonUtility.FromJson<T>(json);
            }
            catch (ArgumentException e){
                throw new FormatException(e.Message, e);
            }
        }

        public static void CheckFormat(int found, int known){
            if (found < 1) throw new FormatException("the format number is missing");
            if (found > known) throw new NewerFormatException("This world was saved by a newer version of the game.");
        }

        /// <summary>
        ///     Whether one version of the game, like 2.10.0, is newer than another, number by number. False when one of them is no
        ///     version, as "dev" in the Editor; what stands behind the numbers does not count.
        /// </summary>
        public static bool IsNewer(string version, string than){
            int[] one = Numbers(version), two = Numbers(than);
            if (one == null || two == null) return false;
            for (int i = 0; i < Math.Max(one.Length, two.Length); i++){
                int a = i < one.Length ? one[i] : 0, b = i < two.Length ? two[i] : 0;
                if (a != b) return a > b;
            }

            return false;
        }

        private static int[] Numbers(string version){
            Match match = Regex.Match(version ?? "", @"^v?([0-9]{1,9}(?:\.[0-9]{1,9}){0,3})(?:[-+ ].*)?$");
            return match.Success ? Array.ConvertAll(match.Groups[1].Value.Split('.'), int.Parse) : null;
        }

        public static bool IsNumber(float value){
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public static string Time(DateTime utc){
            return utc.ToString(TimeFormat, CultureInfo.InvariantCulture);
        }

        /// <summary>The time in a file; the oldest there is when it cannot be read.</summary>
        public static DateTime Time(string text){
            return DateTime.TryParseExact(text, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime time)
                ? time
                : DateTime.MinValue;
        }
    }
}
