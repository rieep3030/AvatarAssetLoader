using System;
using System.Collections.Generic;
using System.Text.Json;

namespace UnityEngine
{
    public static class Application { public static string dataPath; public static bool isBatchMode; }
    public static class Debug { public static readonly List<string> Errors = new List<string>(); public static void LogError(object m) => Errors.Add(m.ToString()); }
    public static class JsonUtility
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { IncludeFields = true };
        public static string ToJson(object o) => JsonSerializer.Serialize(o, o.GetType(), Options);
        public static T FromJson<T>(string s) => JsonSerializer.Deserialize<T>(s, Options);
    }
}

namespace UnityEditor
{
    [AttributeUsage(AttributeTargets.Class)] public class InitializeOnLoadAttribute : Attribute { }
    public static class EditorApplication
    {
        public static Action update; public static event Action quitting;
        public static double timeSinceStartup; public static bool isCompiling, isUpdating, isPlayingOrWillChangePlaymode;
        public static void Quit() => quitting?.Invoke();
    }
    public static class AssetDatabase
    {
        public static readonly List<(string, bool)> Imported = new List<(string, bool)>();
        public static bool IsAssetImportWorkerProcess() => false;
        public static void ImportPackage(string path, bool interactive) => Imported.Add((path, interactive));
    }
}
