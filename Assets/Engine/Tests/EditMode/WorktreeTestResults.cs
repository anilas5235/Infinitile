using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace Engine.Tests.EditMode
{
    /// <summary>
    /// Writes the result of every test run (EditMode and PlayMode) to <c>&lt;project&gt;/Temp/TestResults.xml</c>, and
    /// the performance samples to <c>&lt;project&gt;/Temp/PerformanceTestResults.json</c> when the run has any.
    /// </summary>
    /// <remarks>
    /// The performance test package writes the same two files to <c>Application.persistentDataPath</c>, which every
    /// worktree of this project shares, so two Editors running tests at the same time overwrite each other's results.
    /// That shared copy stays as it is; this one belongs to the project folder. Both files are removed when a run
    /// starts, so a file that is there belongs to the last run that finished in this project.
    /// </remarks>
    [InitializeOnLoad]
    internal sealed class WorktreeTestResults : ICallbacks
    {
        internal const string XmlFileName = "TestResults.xml";
        internal const string JsonFileName = "PerformanceTestResults.json";

        static WorktreeTestResults()
        {
            ScriptableObject.CreateInstance<TestRunnerApi>().RegisterCallbacks(new WorktreeTestResults());
        }

        internal static string Folder => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Temp");
        internal static string XmlPath => Path.Combine(Folder, XmlFileName);
        internal static string JsonPath => Path.Combine(Folder, JsonFileName);

        public void RunStarted(ITestAdaptor testsToRun)
        {
            TryDelete(XmlPath);
            TryDelete(JsonPath);
        }

        public void RunFinished(ITestResultAdaptor result)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var xmlTemp = XmlPath + ".tmp";
                TestRunnerApi.SaveResultToFile(result, xmlTemp);
                if (File.Exists(xmlTemp)) MoveOver(xmlTemp, XmlPath);

                var run = PerformanceRun(result);
                if (run == null) return;
                var jsonTemp = JsonPath + ".tmp";
                File.WriteAllText(jsonTemp, JsonUtility.ToJson(run, true));
                MoveOver(jsonTemp, JsonPath);
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null,
                    "Saving performance results to: {0}", JsonPath);
            }
            catch (Exception e)
            {
                // A warning, not an error: an error log at run end would mark the run as failed.
                Debug.LogWarning($"WorktreeTestResults: could not write the project's test results: {e}");
            }
        }

        public void TestStarted(ITestAdaptor test) { }

        public void TestFinished(ITestResultAdaptor result) { }

        /// <summary>
        /// The performance package's own parser (<c>TestResultsParser.GetPerformanceTestRunData</c>) is internal, so it
        /// is called by reflection. Returns null when the run has no performance samples or the package has changed.
        /// </summary>
        static object PerformanceRun(ITestResultAdaptor result)
        {
            var parser = Type.GetType("Unity.PerformanceTesting.Editor.TestResultsParser, Unity.PerformanceTesting.Editor");
            var method = parser?.GetMethod("GetPerformanceTestRunData", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public,
                null, new[] { typeof(ITestResultAdaptor) }, null);
            if (method == null) return null;
            try
            {
                return method.Invoke(null, new object[] { result });
            }
            catch (TargetInvocationException)
            {
                return null; // the parser throws on outputs it cannot read; the XML still holds the samples
            }
        }

        static void MoveOver(string source, string destination)
        {
            if (File.Exists(destination)) File.Replace(source, destination, null);
            else File.Move(source, destination);
        }

        static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException)
            {
                // a reader holds it open; the run end overwrites it anyway
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
