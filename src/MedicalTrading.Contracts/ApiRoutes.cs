namespace MedicalTrading.Contracts;

/// <summary>
/// Every API route lives here so server and clients can never disagree on a URL.
/// The "v1" prefix lets a future mobile client keep working while v2 evolves.
/// </summary>
public static class ApiRoutes
{
    public const string Base = "api/v1";

    public static class Auth
    {
        public const string Prefix = Base + "/auth";
        public const string Login = Prefix + "/login";
        public const string Me = Prefix + "/me";
        public const string ChangePassword = Prefix + "/change-password";
    }

    public static class Server
    {
        public const string Prefix = Base + "/system";
        public const string Info = Prefix + "/info";
    }

    /// <summary>The company profile printed on document headers (one per database).</summary>
    public static class Company
    {
        public const string Prefix = Base + "/company";
        public const string Logo = Prefix + "/logo";
    }

    /// <summary>SDG per 1 USD. GET Prefix = history (?from&amp;to&amp;page&amp;pageSize), POST Prefix = set a new rate.</summary>
    public static class ExchangeRates
    {
        public const string Prefix = Base + "/exchange-rates";
        public const string Current = Prefix + "/current";
    }

    /// <summary>Database backup and restore (admin.backup). Changes are accepted only from the Main Computer.</summary>
    public static class Backup
    {
        public const string Prefix = Base + "/backup";
        public const string Status = Prefix + "/status";
        public const string Settings = Prefix + "/settings";
        public const string Run = Prefix + "/run";
        public const string Files = Prefix + "/files";
        public const string Restore = Prefix + "/restore";
        /// <summary>?count=N (newest first).</summary>
        public const string Log = Prefix + "/log";
    }

    public const string Health = "health";
}
