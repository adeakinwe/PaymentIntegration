using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using PaymentLite.Api.DTOs;
using PaymentLite.Api.Exceptions;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Services.RateLimiting;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace BankingLite.Api.Controllers
{
    [ApiController]
    [Route("api/auth")]
    public class AuthController : ControllerBase
    {
        private readonly IUserRepository _userRepo;
        private readonly IConfiguration _configuration;
        public AuthController(IUserRepository userRepo, IConfiguration configuration)
        {
            _userRepo = userRepo;
            _configuration = configuration;
        }

        [HttpPost("register")]
        [Authorize(Policy = "AdminOnly")]
        public async Task<IActionResult> Register([FromBody] RegisterRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrWhiteSpace(request.Email) 
            || string.IsNullOrWhiteSpace(request.Role) || string.IsNullOrWhiteSpace(request.Password))
                return BadRequest("FullName, Email, Role and Password are required.");

            try
            {
                var user = await _userRepo.Register(request);

                return CreatedAtAction(nameof(Register), new { user.Id }, new { user.Id, user.UserName, user.Email, user.Role });
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(ex.Message);
            }
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] LoginRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.UserName) || string.IsNullOrWhiteSpace(request.Password))
                return BadRequest("Email and Password are required.");

            var user = await _userRepo.Login(request);

            if (user == null)
                return Unauthorized("Invalid credentials.");

            var token = GenerateJwtToken(user);

            return Ok(new AuthResponse
            {
                Id = user.Id,
                UserName = user.UserName,
                Email = user.Email,
                Role = user.Role,
                Token = token
            });
        }

        [HttpGet("user/{searchParam}")]
        [EnableRateLimiting(RateLimitPolicies.PublicRead)]
        public async Task<IActionResult> GetUserByEmail(string searchParam)     
        {
            try
            {
                var user = await _userRepo.GetUserByUserNameOrEmail(searchParam);
                return Ok(user);
            }
            catch (NotFoundException ex)
            {
                throw new NotFoundException($"{ex.Message}");
            }
            catch (Exception ex)
            {
                throw new Exception($"Error retrieving user: {ex.Message}");
            }
        }

        private string GenerateJwtToken(UserResponse user)
        {
            var jwtSettings = _configuration.GetSection("Jwt");
            var secret = jwtSettings.GetValue<string>("Key") ?? throw new InvalidOperationException("Jwt:Key must be configured");
            var issuer = jwtSettings.GetValue<string>("Issuer") ?? "PaymentLiteAPI";
            var audience = jwtSettings.GetValue<string>("Audience") ?? "PaymentLiteAPI";
            var expires = DateTime.UtcNow.AddHours(1);

            var claims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Role, user.Role)
            };

            var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
            var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

            var token = new JwtSecurityToken(
                issuer,
                audience,
                claims,
                expires: expires,
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(token);
        }
    }
}