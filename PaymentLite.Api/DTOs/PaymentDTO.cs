namespace PaymentLite.Api.DTOs
{
    public class PaymentRequest
    {
#pragma warning disable IDE1006 // Naming Styles
        public long senderId { get; set; }
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public long receiverId { get; set; }
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public decimal amount { get; set; }
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public string email { get; set; } = null!;
#pragma warning restore IDE1006 // Naming Styles
    }

    public class PaymentResponse
    {
#pragma warning disable IDE1006 // Naming Styles
        public long senderId { get; set; }
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public long receiverId { get; set; }
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public decimal amount { get; set; }
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public string status { get; set; } = null!;
#pragma warning restore IDE1006 // Naming Styles
#pragma warning disable IDE1006 // Naming Styles
        public DateTime dateCreated { get; set; }
#pragma warning restore IDE1006 // Naming Styles
    }

    public class PaymentGatewayResponse
    {
        public bool Success { get; set; }
        public string? Reference { get; set; }
        public string? Message { get; set; }
        public string? Status { get; set; }
    }

    public class GatewayResponse
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public GatewayData? Data { get; set; }
        public string? Reference { get; set; }
        public string? Status { get; set; }
    }

    public class GatewayData
    {
        public string? Reference { get; set; }
        public string? AuthorizationUrl { get; set; }
    }
}