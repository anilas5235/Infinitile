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
    ///         <item><see cref="Slow" />: long walks and flights of the player; the daily run has them.</item>
    ///         <item><see cref="Report" />: runs that only print pipeline timings, run on request.</item>
    ///     </list>
    ///     <see cref="Body" />, <see cref="UI" />, <see cref="Wind" />, <see cref="Saves" />, <see cref="Inventory" /> and
    ///     <see cref="WorldStart" /> are not tiers but areas, as in the EditMode <c>TestAreas</c>: their tests are plain, and only
    ///     changes to what they check bring them.
    /// </summary>
    internal static class PlayModeTestTiers{
        public const string Window = "Window";
        public const string WindowReason = "Window: needs a visible Editor window";
        public const string Gate = "Gate";
        public const string GateReason = "Gate: PlayMode timing gate, runs in the daily run";
        public const string Slow = "SlowPlayMode";
        public const string SlowReason = "Slow: runs in the daily run";
        public const string Body = "AreaBody";
        public const string UI = "AreaUI";
        public const string Wind = "AreaWind";
        public const string Saves = "AreaSaves";
        public const string Inventory = "AreaInventory";
        public const string WorldStart = "AreaWorldStart";
        public const string Report = "Report";
        public const string ReportReason = "Report: prints pipeline timings only, run on request";
    }
}
