namespace Kable.Security.Tests.Guards;

using Common.Testing.Traits;
using Kable.Core.Security;
using Kable.Security.Guards;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class TokenAuthValidatorTests
{
    [Fact]
    public void ValidateToken_WhenAuthDisabled_AlwaysReturnsTrue()
    {
        var validator = new TokenAuthValidator(new SecurityTransportOptions
        {
            RequireTokenAuthentication = false
        });

        validator.ValidateToken(null).ShouldBeTrue();
        validator.ValidateToken("any-random-token").ShouldBeTrue();
        validator.ValidateHeader(null).ShouldBeTrue();
    }

    [Fact]
    public void ValidateToken_StaticTokens_ValidatesCorrectly()
    {
        var validator = new TokenAuthValidator(new SecurityTransportOptions
        {
            RequireTokenAuthentication = true,
            ValidTokens = { "secret-token-123", "secret-token-456" }
        });

        validator.ValidateToken("secret-token-123").ShouldBeTrue();
        validator.ValidateToken("secret-token-456").ShouldBeTrue();
        validator.ValidateToken("wrong-token").ShouldBeFalse();
        validator.ValidateToken(null).ShouldBeFalse();
        validator.ValidateToken("").ShouldBeFalse();
    }

    [Fact]
    public void ValidateHeader_BearerPrefix_StripsAndValidates()
    {
        var validator = new TokenAuthValidator(new SecurityTransportOptions
        {
            RequireTokenAuthentication = true,
            ValidTokens = { "valid-jwt-token" }
        });

        validator.ValidateHeader("Bearer valid-jwt-token").ShouldBeTrue();
        validator.ValidateHeader("bearer valid-jwt-token").ShouldBeTrue();
        validator.ValidateHeader("valid-jwt-token").ShouldBeTrue();
        validator.ValidateHeader("Bearer invalid-token").ShouldBeFalse();
        validator.ValidateHeader(null).ShouldBeFalse();
        validator.ValidateHeader("   ").ShouldBeFalse();
    }

    [Fact]
    public void ValidateToken_WithCustomValidator_InvokesCustomPredicate()
    {
        var validator = new TokenAuthValidator(new SecurityTransportOptions
        {
            RequireTokenAuthentication = true,
            CustomTokenValidator = token => token.StartsWith("CUSTOM_", System.StringComparison.Ordinal)
        });

        validator.ValidateToken("CUSTOM_VALID_TOKEN").ShouldBeTrue();
        validator.ValidateToken("STANDARD_TOKEN").ShouldBeFalse();
        validator.ValidateHeader("Bearer CUSTOM_VALID_TOKEN").ShouldBeTrue();
    }
}
