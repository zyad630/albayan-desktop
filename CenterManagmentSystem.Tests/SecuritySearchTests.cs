using Xunit;
using CenterManagmentSystem.Services;
using System.Text;

namespace CenterManagmentSystem.Tests
{
    public class SecuritySearchTests
    {
        private readonly SecurityService _securityService;

        public SecuritySearchTests()
        {
            _securityService = new SecurityService();
        }

        [Theory]
        [InlineData("أحمد", "احمد")]
        [InlineData("إبراهيم", "ابراهيم")]
        [InlineData("فاطمة", "فاطمه")]
        [InlineData("آمال", "امال")]
        [InlineData("ليلـى", "ليلي")]
        [InlineData(" نـور ", "نور")]
        public void Normalize_Arabic_ShouldWork(string input, string expected)
        {
            var result = _securityService.Normalize(input);
            Assert.Equal(expected, result);
        }

        [Fact]
        public void Encryption_Decryption_ShouldBeReversible()
        {
            var original = "29901011234567";
            var encrypted = _securityService.Encrypt(original);
            var decrypted = _securityService.Decrypt(encrypted);

            Assert.NotEqual(original, encrypted);
            Assert.Equal(original, decrypted);
        }

        [Fact]
        public void Decrypt_Plain_ShouldReturnOriginal()
        {
            var plain = "NotBase64";
            var decrypted = _securityService.Decrypt(plain);
            Assert.Equal(plain, decrypted);
        }
    }
}
