namespace WindowsMediaPlatform.Tests
{
    /// <summary>
    /// Test classes that initialise the static <see cref="Tools.Logger"/>. Logger.Init disposes the
    /// previous loggers, so these classes must not run in parallel.
    /// </summary>
    public static class LoggerCollection
    {
        public const string Name = "Logger";
    }
}
