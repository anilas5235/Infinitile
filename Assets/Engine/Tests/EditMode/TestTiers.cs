namespace Engine.Tests.EditMode{
    /// <summary>
    ///     Test tiers. Docs/Tools/select_tests.py picks a pull request's tests by the changed files and the fixtures'
    ///     <see cref="TestAreas" />; the rules are in the skill unity-tests, the commands come from the script. A plain run
    ///     leaves out every explicit test, so the slower tiers are explicit as well as categorised.
    ///     <list type="bullet">
    ///         <item><see cref="Smoke" />: the voxel and asset fixtures, about 1 min; with the chunk hashes enough for a pull
    ///         request that only adds or changes voxels, tiles or textures.</item>
    ///         <item><see cref="Slow" />: tests of 5 s or more, marked with <see cref="SlowTestAttribute" />. The daily run
    ///         has them all, a pull request those of the area it changes.</item>
    ///         <item><see cref="Report" />: tests that print values for tuning and assert little, run on request.</item>
    ///     </list>
    /// </summary>
    internal static class TestTiers{
        public const string Smoke = "Smoke";
        public const string Slow = "Slow";
        public const string Report = "Report";
        public const string ReportReason = "Report: prints values only, run on request";
    }
}
