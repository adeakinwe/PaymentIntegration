namespace PaymentLite.Api.Services.RateLimiting
{
    public static class RateLimitPolicies
    {
        public const string PublicRead = "PublicRead";
        public const string WriteHeavy = "WriteHeavy";
        public const string Sensitive = "Sensitive";
    }
}