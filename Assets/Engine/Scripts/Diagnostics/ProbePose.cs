using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Engine.Scripts.Shots;
using UnityEngine;

namespace Engine.Scripts.Diagnostics{
    /// <summary>
    ///     A place and a view a player measurement stands at: the eye, yaw 0 looking to +z and 90 to +x, and a positive
    ///     pitch looking down, as the shot lists and the console's <c>pose</c> have them.
    /// </summary>
    internal readonly struct ProbePose{
        internal readonly string Name;
        internal readonly Vector3 Eye;
        internal readonly float Yaw, Pitch, TimeOfDay;

        internal ProbePose(string name, Vector3 eye, float yaw, float pitch, float timeOfDay = ShotList.DefaultTime){
            Name = name;
            Eye = eye;
            Yaw = yaw;
            Pitch = pitch;
            TimeOfDay = timeOfDay;
        }

        /// <summary>
        ///     Reads <c>x,y,z[,yaw[,pitch]]</c>, several poses separated by semicolons. False with the reason in
        ///     <paramref name="problem" /> when one of them cannot be read.
        /// </summary>
        internal static bool TryParse(string text, List<ProbePose> into, out string problem){
            problem = null;
            foreach (string part in text.Split(';')){
                if (string.IsNullOrWhiteSpace(part)) continue;
                string[] numbers = part.Split(',');
                float[] v = new float[5];
                bool ok = numbers.Length is >= 3 and <= 5;
                for (int i = 0; ok && i < numbers.Length; i++)
                    ok = float.TryParse(numbers[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) &&
                         Mathf.Abs(v[i]) <= ShotList.MaxCoordinate;
                if (!ok){
                    problem = $"'{part.Trim()}' is not a pose x,y,z[,yaw[,pitch]]";
                    return false;
                }

                into.Add(new ProbePose($"pose {into.Count + 1}", new Vector3(v[0], v[1], v[2]), v[3],
                    Mathf.Clamp(v[4], -ShotList.MaxPitch, ShotList.MaxPitch)));
            }

            if (into.Count == 0) problem = "no pose given";
            return problem == null;
        }

        /// <summary>
        ///     Reads the shots of a shot list (<see cref="ShotList" />) as poses, so a list made for pictures also names
        ///     places to measure. <paramref name="seed" /> is the seed the list was made for, if it says. A list with a field
        ///     of view of its own is refused, for its pictures would show something else than what is measured.
        /// </summary>
        internal static bool TryReadList(string path, List<ProbePose> into, out int? seed, out string problem){
            seed = null;
            string json;
            try{
                json = File.ReadAllText(path);
            }
            catch (System.Exception e){
                problem = $"cannot read {path}: {e.Message}";
                return false;
            }

            if (!ShotList.TryParse(json, out ShotList list, out problem)) return false;
            seed = list.Seed;
            foreach (PlannedShot shot in list.Shots){
                if (shot.Fov != 0f){
                    problem = $"{path}: '{shot.Name}' has its own field of view; the places are measured with the camera's";
                    into.Clear();
                    return false;
                }

                into.Add(new ProbePose(list.Spots[shot.Spot].Name + "/" + shot.Name, shot.Eye, shot.Yaw, shot.Pitch, shot.Time));
            }

            return true;
        }
    }
}
