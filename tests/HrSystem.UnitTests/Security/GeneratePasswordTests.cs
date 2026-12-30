using FluentAssertions;
using HrSystem.Shared.Extensions;

namespace HrSystem.UnitTests.Security;

/// <summary>D-10: temporary passwords always pass the Identity rules (upper, lower, digit, symbol).</summary>
public sealed class GeneratePasswordTests
{
    [Fact]
    public void Temporary_Password_Always_Has_All_Four_Character_Classes()
    {
        for (var i = 0; i < 500; i++)
        {
            var password = Utils.GeneratePassword();

            password.Should().HaveLength(12);
            password.Should().Match(p => p.Any(char.IsUpper), "it needs an upper-case letter");
            password.Should().Match(p => p.Any(char.IsLower), "it needs a lower-case letter");
            password.Should().Match(p => p.Any(char.IsDigit), "it needs a digit");
            password.Should().Match(p => p.Any(c => !char.IsLetterOrDigit(c)), "it needs a symbol");
        }
    }

    [Fact]
    public void Temporary_Passwords_Differ()
    {
        Enumerable.Range(0, 200).Select(_ => Utils.GeneratePassword()).Distinct().Should().HaveCount(200);
    }

    [Fact]
    public void Temporary_Password_Is_At_Least_8_Characters()
    {
        var act = () => Utils.GeneratePassword(7);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
