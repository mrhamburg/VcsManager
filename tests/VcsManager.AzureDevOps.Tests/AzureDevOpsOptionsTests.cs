namespace VcsManager.AzureDevOps.Tests;

public sealed class AzureDevOpsOptionsTests
{
    [Fact]
    public void Validate_WithDevAzureComUrl_DerivesOrganizationName()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = "https://dev.azure.com/test-organization/",
            PersonalAccessToken = "test-token",
        };

        options.Validate();

        Assert.Equal("test-organization", options.GetOrganizationName());
        Assert.Equal(new Uri("https://dev.azure.com/test-organization/"), options.CreateOrganizationUri());
    }

    [Fact]
    public void Validate_WithVisualStudioUrl_DerivesOrganizationName()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = "https://test-organization.visualstudio.com",
            PersonalAccessToken = "test-token",
        };

        options.Validate();

        Assert.Equal("test-organization", options.GetOrganizationName());
    }

    [Fact]
    public void Validate_WithDevAzureComUrlWithoutOrganization_ThrowsArgumentException()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = "https://dev.azure.com",
            PersonalAccessToken = "test-token",
        };

        var exception = Assert.Throws<ArgumentException>(() => options.Validate());

        Assert.Contains("organization", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WithNonHttpUrl_ThrowsArgumentException()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = "ftp://dev.azure.com/test-organization",
            PersonalAccessToken = "test-token",
        };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }

    [Theory]
    [InlineData("https://user:password@dev.azure.com/test-organization")]
    [InlineData("https://dev.azure.com/test-organization?pat=abc")]
    [InlineData("https://dev.azure.com/test-organization#fragment")]
    public void Validate_WithUserInfoQueryOrFragment_ThrowsArgumentExceptionWithoutEchoingUrl(
        string organizationUrl)
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = organizationUrl,
            PersonalAccessToken = "test-token",
        };

        var exception = Assert.Throws<ArgumentException>(() => options.Validate());

        Assert.DoesNotContain("password", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("abc", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_WithHttpServerUrl_IsAccepted()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = "http://tfs.local:8080/tfs/DefaultCollection",
            PersonalAccessToken = "test-token",
        };

        options.Validate();
    }

    [Fact]
    public void Validate_WithEmptyApiVersion_ThrowsArgumentException()
    {
        var options = new AzureDevOpsOptions
        {
            OrganizationUrl = "https://dev.azure.com/test-organization",
            PersonalAccessToken = "test-token",
            ApiVersion = " ",
        };

        Assert.Throws<ArgumentException>(() => options.Validate());
    }

    [Fact]
    public void Validate_DoesNotIncludeTokenInMessage()
    {
        var options = new AzureDevOpsOptions { PersonalAccessToken = "super-secret-token" };

        var exception = Assert.Throws<ArgumentException>(() => options.Validate());

        Assert.DoesNotContain("super-secret-token", exception.Message, StringComparison.Ordinal);
    }
}
