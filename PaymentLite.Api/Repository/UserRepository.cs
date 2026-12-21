using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Data;
using PaymentLite.Api.DTOs;
using PaymentLite.Api.Exceptions;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Repository
{
    public class UserRepository : IUserRepository
    {
        private readonly PaymentLiteDbContext _dbContext;

        public UserRepository(PaymentLiteDbContext dbContext)
        {
            _dbContext = dbContext;
        }

        public async Task<UserResponse> GetUserById(int id)
        {
            return await _dbContext.Users
                .Where(u => u.Id == id)
                .Select(u => new UserResponse
                {
                    Id = u.Id,
                    UserName = u.UserName,
                    Email = u.Email,
                    Role = u.Role
                })
                .FirstOrDefaultAsync() ?? throw new NotFoundException("User not found");
        }

        public async Task<UserResponse> GetUserByUserNameOrEmail(string searchParam)
        {
            return await _dbContext.Users
                .Where(u => u.UserName == searchParam || u.Email == searchParam)
                .Select(u => new UserResponse
                {
                    Id = u.Id,
                    UserName = u.UserName,
                    Email = u.Email,
                    Role = u.Role
                })
                .FirstOrDefaultAsync() ?? throw new NotFoundException("User not found");
        }

        public async Task<UserResponse> Login(LoginRequest request)
        {
            var user = await _dbContext.Users.SingleOrDefaultAsync(u => u.UserName == request.UserName);
            if (user == null)
                throw new NotFoundException("User not found");

            if (!VerifyPasswordHash(request.Password, user.PasswordHash, user.PasswordSalt))
                throw new Exception("Invalid password");

            var userResponse = new UserResponse
            {
                Id = user.Id,
                UserName = user.UserName,
                Email = user.Email,
                Role = user.Role
            };
            
            return userResponse;
        }

        public async Task<UserResponse> Register(RegisterRequest request)
        {
            if (await _dbContext.Users.AnyAsync(u => u.UserName == request.UserName))
                throw new InvalidOperationException("UserName is already registered.");

            if (await _dbContext.Users.AnyAsync(u => u.Email == request.Email))
                throw new InvalidOperationException("Email is already registered.");

            CreatePasswordHash(request.Password, out var hash, out var salt);

            var user = new User
            {
                UserName = request.UserName,
                Email = request.Email,
                Role = request.Role,
                PasswordHash = hash,
                PasswordSalt = salt
            };

            _dbContext.Users.Add(user);
            await _dbContext.SaveChangesAsync();

            var userResponse = new UserResponse
            {
                Id = user.Id,
                UserName = user.UserName,
                Email = user.Email,
                Role = user.Role
            };
            return userResponse;
        }

        private static void CreatePasswordHash(string password, out byte[] passwordHash, out byte[] passwordSalt)
        {
            using var hmac = new HMACSHA512();
            passwordSalt = hmac.Key;
            passwordHash = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(password));
        }

        private static bool VerifyPasswordHash(string password, byte[] storedHash, byte[] storedSalt)
        {
            using var hmac = new HMACSHA512(storedSalt);
            var computedHash = hmac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(password));
            return computedHash.SequenceEqual(storedHash);
        }
    }
}