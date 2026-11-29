namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     PlayMode test tiers, the counterpart of the EditMode <c>TestTiers</c>: the explicit tests are categorised too,
    ///     because the Editor's runner cannot exclude a category.
    ///     <list type="bullet">
    ///         <item><see cref="Gate" />: frame-time and throughput gates that rebuild the world several times or
    ///         compare two timed runs; the full tier runs them, the PR tier leaves them out.</item>
    ///         <item><see cref="Report" />: runs that only print pipeline timings, run on request.</item>
    ///     </list>
    /// </summary>
    internal static class PlayModeTestTiers{
        public const string Gate = "Gate";
        public const string GateReason = "Gate: PlayMode timing gate, runs in the full tier";
        public const string Report = "Report";
        public const string ReportReason = "Report: prints pipeline timings only, run on request";
    }
}
