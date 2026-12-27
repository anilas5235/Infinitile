using UnityEditor;
using UnityEditor.TestTools.TestRunner.Api;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Plain log lines carry no stack trace while tests run (EditMode and PlayMode): building the voxel registry logs a
    ///     line per voxel and texture, and the traces made the log of one run 250 MB. Warnings and errors keep theirs.
    /// </summary>
    [InitializeOnLoad]
    internal sealed class QuietTestLogs : ICallbacks{
        private const string Previous = "Engine.QuietTestLogs.Previous"; // a PlayMode run reloads the domain

        static QuietTestLogs(){
            ScriptableObject.CreateInstance<TestRunnerApi>().RegisterCallbacks(new QuietTestLogs());
        }

        public void RunStarted(ITestAdaptor testsToRun){
            // A run that broke off never came to its end: then the lines are still quiet, and what was set before is stored.
            StackTraceLogType now = Application.GetStackTraceLogType(LogType.Log);
            if (now != StackTraceLogType.None) SessionState.SetInt(Previous, (int)now);
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        }

        public void RunFinished(ITestResultAdaptor result){
            Application.SetStackTraceLogType(LogType.Log, (StackTraceLogType)SessionState.GetInt(Previous, (int)StackTraceLogType.ScriptOnly));
        }

        public void TestStarted(ITestAdaptor test){ }

        public void TestFinished(ITestResultAdaptor result){ }
    }
}
