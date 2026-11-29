namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Test tiers (2026-11-29). A plain run leaves out every explicit test, so it holds only the fast tests; the
    ///     Editor's runner cannot exclude a category, so the slower tiers are explicit as well as categorised.
    ///     <list type="bullet">
    ///         <item>No Unity run: a pull request that changes only spec or docs files.</item>
    ///         <item><see cref="Smoke" />: the voxel and asset fixtures, about 1 min; enough for a pull request that only
    ///         adds or changes voxels, tiles, textures or make_tiles.py. Code and shader changes take the PR tier.</item>
    ///         <item>PR tier: every plain EditMode and PlayMode test, about 9 min with the Editor start.</item>
    ///         <item><see cref="Slow" />: EditMode tests of 5 s or more per method (world-scale comparisons,
    ///         statistics); the full tier adds them, with the PlayMode Gate tests and the Performance assembly.</item>
    ///         <item><see cref="Report" />: tests that print values for tuning and assert little, run on request.</item>
    ///     </list>
    ///     The commands are in Assets/Engine/Docs/SystemOverview.md.
    /// </summary>
    internal static class TestTiers{
        public const string Smoke = "Smoke";
        public const string Slow = "Slow";
        public const string SlowReason = "Slow: runs in the full tier";
        public const string Report = "Report";
        public const string ReportReason = "Report: prints values only, run on request";
    }
}
