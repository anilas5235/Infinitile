using System;
using System.Collections.Generic;
using System.Globalization;
using Engine.Scripts.WorldGen.Settings;
using UnityEngine;

namespace Engine.Scripts.Shots{
    /// <summary>
    ///     One planned picture: where the eye is, where it looks, the camera's field of view, the time of day, whether
    ///     the HUD is in the picture, and the file it goes to (relative to the run's output folder).
    /// </summary>
    public readonly struct PlannedShot{
        public readonly int Spot;
        public readonly string Name;
        public readonly string File;
        public readonly Vector3 Eye;
        public readonly float Yaw, Pitch, Fov, Time;
        public readonly bool Hud;

        public PlannedShot(int spot, string name, string file, Vector3 eye, float yaw, float pitch, float fov, float time,
            bool hud){
            Spot = spot;
            Name = name;
            File = file;
            Eye = eye;
            Yaw = yaw;
            Pitch = pitch;
            Fov = fov;
            Time = time;
            Hud = hud;
        }
    }

    /// <summary>A place the player is moved to once; its shots are taken without moving the world's focus far.</summary>
    public sealed class ShotSpot{
        public string Name;

        /// <summary>Where the eye waits for the world to be built; the first shot's eye when not given.</summary>
        public Vector3 At;
    }

    /// <summary>
    ///     A shot list (DEC-899): a name, the seed it was made for (a run on another seed stops), the picture size, the
    ///     defaults for every shot, and spots, each with single shots and an orbit of yaws × pitches around a target.
    ///     Read from JSON with <see cref="Parse" />; yaw 0 looks to +z, 90 to +x; a positive pitch looks down.
    /// </summary>
    public sealed class ShotList{
        public const int DefaultWidth = 1920, DefaultHeight = 1080;

        /// <summary>A fov of 0 keeps the camera's own.</summary>
        public const float DefaultFov = 0f, DefaultTime = 12.5f;

        /// <summary>The steepest pitch the player's camera takes (its look limit).</summary>
        public const float MaxPitch = 80f;

        /// <summary>The largest position on any axis a list may name; block coordinates must stay well inside int.</summary>
        public const float MaxCoordinate = 1_000_000f;

        public string Name = "shots";

        /// <summary>The world seed the list was made for; null when it does not say.</summary>
        public int? Seed;

        public int Width = DefaultWidth, Height = DefaultHeight;
        public readonly List<ShotSpot> Spots = new();

        /// <summary>Every shot, spot by spot in list order (the single shots of a spot, then its orbit).</summary>
        public readonly List<PlannedShot> Shots = new();

        /// <summary>
        ///     Reads a shot list. Errors name the place in the list, e.g. "spots[1].shots[0]: pos needs 3 numbers".
        /// </summary>
        public static bool TryParse(string json, out ShotList list, out string error){
            list = null;
            error = null;
            object root;
            try{
                root = JsonReader.Parse(json);
            }
            catch (FormatException e){
                error = "not valid JSON: " + e.Message;
                return false;
            }

            if (root is not Dictionary<string, object> top){
                error = "the list must be a JSON object";
                return false;
            }

            ShotList result = new();
            try{
                result.Read(top);
            }
            catch (FormatException e){
                error = e.Message;
                return false;
            }

            if (result.Shots.Count == 0){
                error = "the list has no shots";
                return false;
            }

            list = result;
            return true;
        }

        private void Read(Dictionary<string, object> top){
            Name = Text(top, "name", "list") ?? Name;
            if (!IsFileName(Name)) throw new FormatException($"name '{Name}' may only have letters, digits, - and _");
            if (top.TryGetValue("seed", out object seed) && seed != null) Seed = WholeNumber(seed, "seed");
            Width = (int)Number(top, "width", DefaultWidth, "list", 16, 8192);
            Height = (int)Number(top, "height", DefaultHeight, "list", 16, 8192);

            Dictionary<string, object> defaults = Object(top, "defaults", "list");
            Settings shared = new Settings(DefaultFov, DefaultTime, false).Over(defaults, "defaults");

            if (!top.TryGetValue("spots", out object spotsValue) || spotsValue is not List<object> spots || spots.Count == 0)
                throw new FormatException("the list needs \"spots\": a list of spots");

            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            for (int s = 0; s < spots.Count; s++){
                string where = $"spots[{s}]";
                if (spots[s] is not Dictionary<string, object> spot) throw new FormatException($"{where}: a spot must be an object");
                string spotName = Text(spot, "name", where) ?? $"spot{s + 1}";
                if (!IsFileName(spotName)) throw new FormatException($"{where}: name '{spotName}' may only have letters, digits, - and _");
                if (Array.IndexOf(ReservedSpotNames, spotName.ToLowerInvariant()) >= 0)
                    throw new FormatException($"{where}: the spot name '{spotName}' is taken by the sheets");
                if (!names.Add(spotName)) throw new FormatException($"{where}: the spot name '{spotName}' is used twice");
                Settings settings = shared.Over(Object(spot, "defaults", where), where + ".defaults");
                int first = Shots.Count;
                HashSet<string> shotNames = new(StringComparer.OrdinalIgnoreCase);

                if (spot.TryGetValue("shots", out object shotsValue) && shotsValue != null){
                    if (shotsValue is not List<object> shots) throw new FormatException($"{where}: \"shots\" must be a list");
                    for (int i = 0; i < shots.Count; i++){
                        string at = $"{where}.shots[{i}]";
                        if (shots[i] is not Dictionary<string, object> shot) throw new FormatException($"{at}: a shot must be an object");
                        string name = Text(shot, "name", at) ?? $"s{i + 1:00}";
                        Vector3 eye = Vector(shot, "pos", at);
                        float yaw = Number(shot, "yaw", 0f, at, -3600f, 3600f);
                        float pitch = Number(shot, "pitch", 0f, at, -MaxPitch, MaxPitch);
                        Add(s, spotName, name, eye, yaw, pitch, settings.Over(shot, at), shotNames, at);
                    }
                }

                if (spot.TryGetValue("orbit", out object orbitValue) && orbitValue != null){
                    string at = where + ".orbit";
                    if (orbitValue is not Dictionary<string, object> orbit) throw new FormatException($"{at}: must be an object");
                    Vector3 target = Vector(orbit, "target", at);
                    float distance = Number(orbit, "distance", 0f, at, 1f, 2000f);
                    if (distance <= 0f) throw new FormatException($"{at}: needs \"distance\"");
                    int yaws = (int)Number(orbit, "yaws", 8f, at, 1f, 64f);
                    float startYaw = Number(orbit, "startYaw", 0f, at, -360f, 360f);
                    List<float> pitches = Numbers(orbit, "pitches", at, -MaxPitch, MaxPitch);
                    if (pitches.Count == 0) pitches.Add(Number(orbit, "pitch", 20f, at, -MaxPitch, MaxPitch));
                    Settings orbitSettings = settings.Over(orbit, at);
                    for (int p = 0; p < pitches.Count; p++)
                    for (int y = 0; y < yaws; y++){
                        float yaw = startYaw + 360f * y / yaws;
                        float pitch = pitches[p];
                        string name = $"orbit_y{Mathf.RoundToInt(Mathf.Repeat(yaw, 360f)):000}_p{Mathf.RoundToInt(pitch):00;-00}";
                        Add(s, spotName, name, OrbitEye(target, distance, yaw, pitch), yaw, pitch, orbitSettings, shotNames, at);
                    }
                }

                if (Shots.Count == first) throw new FormatException($"{where}: the spot has no shots (\"shots\" or \"orbit\")");
                Vector3 waitAt = spot.ContainsKey("at") ? Vector(spot, "at", where) : Shots[first].Eye;
                Spots.Add(new ShotSpot{ Name = spotName, At = waitAt });
            }
        }

        private void Add(int spot, string spotName, string name, Vector3 eye, float yaw, float pitch, Settings settings,
            HashSet<string> names, string at){
            if (!IsFileName(name)) throw new FormatException($"{at}: name '{name}' may only have letters, digits, - and _");
            if (!names.Add(name)) throw new FormatException($"{at}: the shot name '{name}' is used twice in the spot");
            Shots.Add(new PlannedShot(spot, name, $"{spotName}/{name}.png", eye, yaw, pitch, settings.Fov, settings.Time,
                settings.Hud));
        }

        /// <summary>The eye <paramref name="distance" /> away from the target, looking at it with this yaw and pitch.</summary>
        public static Vector3 OrbitEye(Vector3 target, float distance, float yaw, float pitch){
            return target - Quaternion.Euler(pitch, yaw, 0f) * Vector3.forward * distance;
        }

        /// <summary>Spot names the sheet builder uses for its own files (<c>sheets/overview.jpg</c>).</summary>
        public static readonly string[] ReservedSpotNames = { "overview", "sheets" };

        /// <summary>Letters, digits, '-' and '_', and not a name Windows keeps for devices: safe as a file or folder name.</summary>
        public static bool IsFileName(string name){
            if (string.IsNullOrEmpty(name) || name.Length > 64) return false;
            foreach (char c in name)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_'))
                    return false;
            return !IsDeviceName(name);
        }

        private static bool IsDeviceName(string name){
            string upper = name.ToUpperInvariant();
            if (upper is "CON" or "PRN" or "AUX" or "NUL") return true;
            return upper.Length == 4 && (upper.StartsWith("COM") || upper.StartsWith("LPT")) && upper[3] is >= '0' and <= '9';
        }

        // ── Reading values ───────────────────────────────────────────────────

        /// <summary>The per-shot values a list, a spot, an orbit or a shot may set; the inner one wins.</summary>
        private readonly struct Settings{
            public readonly float Fov, Time;
            public readonly bool Hud;

            public Settings(float fov, float time, bool hud){
                Fov = fov;
                Time = time;
                Hud = hud;
            }

            public Settings Over(Dictionary<string, object> values, string at){
                if (values == null) return this;
                return new Settings(Number(values, "fov", Fov, at, 0f, 120f), Number(values, "time", Time, at, 0f, 24f),
                    Bool(values, "hud", Hud, at));
            }
        }

        private static string Text(Dictionary<string, object> values, string key, string at){
            if (!values.TryGetValue(key, out object value) || value == null) return null;
            return value as string ?? throw new FormatException($"{at}: \"{key}\" must be text");
        }

        private static Dictionary<string, object> Object(Dictionary<string, object> values, string key, string at){
            if (!values.TryGetValue(key, out object value) || value == null) return null;
            return value as Dictionary<string, object> ?? throw new FormatException($"{at}: \"{key}\" must be an object");
        }

        private static bool Bool(Dictionary<string, object> values, string key, bool fallback, string at){
            if (!values.TryGetValue(key, out object value) || value == null) return fallback;
            return value is bool b ? b : throw new FormatException($"{at}: \"{key}\" must be true or false");
        }

        private static int WholeNumber(object value, string what){
            if (value is double d && Math.Floor(d) == d && d >= int.MinValue && d <= int.MaxValue) return (int)d;
            throw new FormatException($"\"{what}\" must be a whole number");
        }

        private static float Number(object value, string what){
            if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d)) return (float)d;
            throw new FormatException($"\"{what}\" must be a number");
        }

        private static float Number(Dictionary<string, object> values, string key, float fallback, string at, float min,
            float max){
            if (!values.TryGetValue(key, out object value) || value == null) return fallback;
            float number = Number(value, $"{at}.{key}");
            if (number < min || number > max)
                throw new FormatException(
                    $"{at}: \"{key}\" must be {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}");
            return number;
        }

        private static List<float> Numbers(Dictionary<string, object> values, string key, string at, float min, float max){
            List<float> result = new();
            if (!values.TryGetValue(key, out object value) || value == null) return result;
            if (value is not List<object> items) throw new FormatException($"{at}: \"{key}\" must be a list of numbers");
            foreach (object item in items){
                float number = Number(item, $"{at}.{key}");
                if (number < min || number > max)
                    throw new FormatException(
                        $"{at}: \"{key}\" values must be {min.ToString(CultureInfo.InvariantCulture)} to {max.ToString(CultureInfo.InvariantCulture)}");
                result.Add(number);
            }

            return result;
        }

        private static Vector3 Vector(Dictionary<string, object> values, string key, string at){
            if (!values.TryGetValue(key, out object value) || value is not List<object> items || items.Count != 3)
                throw new FormatException($"{at}: \"{key}\" needs 3 numbers [x, y, z]");
            Vector3 v = new(Number(items[0], $"{at}.{key}"), Number(items[1], $"{at}.{key}"), Number(items[2], $"{at}.{key}"));
            if (Mathf.Abs(v.x) > MaxCoordinate || Mathf.Abs(v.y) > MaxCoordinate || Mathf.Abs(v.z) > MaxCoordinate)
                throw new FormatException(
                    $"{at}: \"{key}\" must lie within ±{MaxCoordinate.ToString(CultureInfo.InvariantCulture)} on every axis");
            return v;
        }
    }
}
