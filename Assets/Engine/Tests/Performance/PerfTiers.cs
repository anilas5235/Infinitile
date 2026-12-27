namespace Engine.Tests.Performance{
    /// <summary>
    ///     The parts of the performance tests. A plain run of the assembly times the everyday rows alone (about 3 min): the six
    ///     chunk classes in every stage, the shipped point build and the micro benchmarks. The rest is explicit:
    ///     <list type="bullet">
    ///         <item><see cref="Full" />: the full suite, every biome and feature (<see cref="FullPerfSuite" />).</item>
    ///         <item><see cref="Detail" />: rows with a part switched off, single passes and single places, for finding out where a cost comes from.</item>
    ///     </list>
    /// </summary>
    internal static class PerfTiers{
        public const string Full = "PerfFull";
        public const string Detail = "PerfDetail";
        public const string DetailReason = "Detail: run on request";
    }
}
