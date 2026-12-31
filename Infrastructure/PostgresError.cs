using Npgsql;

namespace altinnendata_api.Infrastructure
{
    /// <summary>
    /// The Postgres error behind a failed save. EF Core and Npgsql wrap it in one or more exceptions, so the inner
    /// exceptions are searched.
    /// </summary>
    public static class PostgresError
    {
        public static PostgresException? Find(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is PostgresException postgres) return postgres;
            }
            return null;
        }

        /// <summary>A unique index refused the save. With <paramref name="constraint"/>, only that index counts.</summary>
        public static bool IsUniqueViolation(Exception ex, string? constraint = null) =>
            Find(ex) is { SqlState: PostgresErrorCodes.UniqueViolation } postgres
            && (constraint == null || postgres.ConstraintName == constraint);
    }
}
