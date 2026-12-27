public static class ModuleInitializer
{
    // An answer of Pass or None is the point of many of these snapshots, so values that happen to be a
    // type's default are written out rather than left off
    [ModuleInitializer]
    public static void Initialize() =>
        VerifierSettings.AddExtraSettings(_ => _.DefaultValueHandling = Argon.DefaultValueHandling.Include);
}
