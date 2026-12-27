namespace Engine.Tests.PlayMode{
    /// <summary>
    ///     PlayMode test tiers, the counterpart of the EditMode <c>TestTiers</c>: the explicit tests are categorised too,
    ///     because the Editor's runner cannot exclude a category.
    ///     <list type="bullet">
    ///         <item><see cref="Window" />: tests that need a visible Editor window (the HUD's layout, the real player's
    ///         fixed steps); without one they fail or wait for their time-out. The daily run has them, and a pull request
    ///         that touches what they check.</item>
    ///         <item><see cref="Gate" />: frame-time and throughput gates that rebuild the world several times or
    ///         compare two timed runs; the daily run has them.</item>
    ///         <item><see cref="Report" />: runs that only print pipeline timings, run on request.</item>
    ///     </list>
    /// </summary>
    internal static class PlayModeTestTiers{
        public const string Window = "Window";
        public const string WindowReason = "Window: needs a visible Editor window";
        public const string Gate = "Gate";
        public const string GateReason = "Gate: PlayMode timing gate, runs in the daily run";
        public const string Report = "Report";
        public const string ReportReason = "Report: prints pipeline timings only, run on request";
    }
}
