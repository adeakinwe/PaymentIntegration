using PaymentLite.Api.DTOs;

namespace PaymentLite.Api.Interface
{
    public interface IUserRepository
    {
        Task<UserResponse> GetUserById(int id);
        Task<UserResponse> GetUserByUserNameOrEmail(string searchParam);
        Task<UserResponse> Login(LoginRequest request);
        Task<UserResponse> Register(RegisterRequest request);
    }
}