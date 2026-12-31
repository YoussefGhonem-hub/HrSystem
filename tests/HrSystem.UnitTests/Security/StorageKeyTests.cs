using FluentAssertions;
using Storage.AWS3.Services;
using Xunit;

namespace HrSystem.UnitTests.Security;

/// <summary>P9 (MT-12, STR-05): every new object is stored under its organization's folder.</summary>
public sealed class StorageKeyTests
{
    [Fact]
    public void S3_Key_Has_Tenant_Prefix()
    {
        var org = Guid.NewGuid();
        var key = StorageService.BuildKey(org.ToString(), "Contract.PDF");
        key.Should().StartWith($"{org}/").And.EndWith(".pdf");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../../etc")]
    public void Key_Without_Organization_Goes_To_Platform_Folder_And_Never_Escapes(string? folder)
    {
        var key = StorageService.BuildKey(folder, "a.png");
        key.Should().NotContain("..");
        key.Split('/').Should().HaveCount(2);
        if (string.IsNullOrEmpty(folder)) key.Should().StartWith("platform/");
    }
}
