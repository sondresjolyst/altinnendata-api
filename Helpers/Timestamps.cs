namespace altinnendata_api.Helpers
{
    /// <summary>The updatedAt comparison every content save and suggestion shares.</summary>
    public static class Timestamps
    {
        /// <summary>Compared to the millisecond, because a browser and the read tools keep a date no finer than that.</summary>
        public static bool SameMillisecond(DateTime a, DateTime b) => Milliseconds(a) == Milliseconds(b);

        private static long Milliseconds(DateTime value) =>
            (value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value).Ticks / TimeSpan.TicksPerMillisecond;
    }
}
