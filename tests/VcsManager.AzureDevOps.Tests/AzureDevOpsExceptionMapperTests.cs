using System.Net;
using System.Text.Json;
using Microsoft.VisualStudio.Services.Common;
using Microsoft.VisualStudio.Services.Security;
using VcsManager.AzureDevOps.Internal;

namespace VcsManager.AzureDevOps.Tests;

public sealed class AzureDevOpsExceptionMapperTests
{
    [Fact]
    public void MapOperation_WithJsonException_ReturnsProviderException()
    {
        var inner = new JsonException("bad json");

        var mapped = AzureDevOpsExceptionMapper.MapOperation(inner, "ListRepositories");

        var exception = Assert.IsType<VcsProviderException>(mapped);
        Assert.Contains("The response was not valid JSON.", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("bad json", exception.Message, StringComparison.Ordinal);
        Assert.Same(inner, exception.InnerException);
    }


    [Fact]
    public void MapOperation_DoesNotIncludeProviderResponseBody()
    {
        var mapped = AzureDevOpsExceptionMapper.MapOperation(
            new AzureDevOpsApiException(
                HttpStatusCode.Unauthorized,
                "{\"token\":\"super-secret\"}"),
            "ListRepositories");

        Assert.DoesNotContain("super-secret", mapped.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(OperationCanceledException))]
    [InlineData(typeof(TaskCanceledException))]
    public void MapOperation_WithTimeoutCancellation_ReturnsTransientProviderException(
        Type exceptionType)
    {
        var inner = (Exception)Activator.CreateInstance(exceptionType)!;

        var mapped = AzureDevOpsExceptionMapper.MapOperation(inner, "ListRepositories");

        var exception = Assert.IsType<VcsProviderException>(mapped);
        Assert.True(exception.IsTransient);
        Assert.Contains("The request timed out.", exception.Message, StringComparison.Ordinal);
        Assert.Same(inner, exception.InnerException);
    }

    [Fact]
    public void MapOperation_WithUnauthorizedApiException_ReturnsAuthenticationException()
    {
        var mapped = AzureDevOpsExceptionMapper.MapOperation(
            new AzureDevOpsApiException(HttpStatusCode.Unauthorized, string.Empty),
            "ListRepositories");

        Assert.IsType<VcsAuthenticationException>(mapped);
    }

    [Fact]
    public void MapOperation_WithMethodNotAllowedApiException_ReturnsUnsupportedOperation()
    {
        var inner = new AzureDevOpsApiException(HttpStatusCode.MethodNotAllowed, "not allowed");

        var mapped = AzureDevOpsExceptionMapper.MapOperation(inner, "ListRepositories");

        var exception = Assert.IsType<VcsUnsupportedOperationException>(mapped);
        Assert.Equal("ListRepositories", exception.Operation);
        Assert.Same(inner, exception.InnerException);
    }

    [Fact]
    public void MapOperation_WithMethodNotAllowedSdkException_ReturnsUnsupportedOperation()
    {
        var mapped = AzureDevOpsExceptionMapper.MapOperation(
            AzureDevOpsRepositoryTests.CreateResponseException(HttpStatusCode.MethodNotAllowed, "x"),
            "ListRepositories");

        Assert.IsType<VcsUnsupportedOperationException>(mapped);
    }

    [Fact]
    public void MapOperation_WithForbiddenSdkException_ReturnsAuthorizationException()
    {
        var mapped = AzureDevOpsExceptionMapper.MapOperation(
            AzureDevOpsRepositoryTests.CreateResponseException(HttpStatusCode.Forbidden, "x"),
            "ListRepositories");

        Assert.IsType<VcsAuthorizationException>(mapped);
    }

    [Fact]
    public void MapOperation_WithAccessCheckException_ReturnsAuthorizationException()
    {
        var inner = new AccessCheckException("You do not have permission.");

        var mapped = AzureDevOpsExceptionMapper.MapOperation(inner, "ListRepositories");

        var exception = Assert.IsType<VcsAuthorizationException>(mapped);
        Assert.Same(inner, exception.InnerException);
    }

    [Fact]
    public void MapOperation_WithGenericServiceExceptionForMissingPermission_ReturnsAuthorizationException()
    {
        var mapped = AzureDevOpsExceptionMapper.MapOperation(
            new VssServiceException("TF401027: You need the GenericRead permission to perform this action."),
            "ListRepositories");

        Assert.IsType<VcsAuthorizationException>(mapped);
    }

    [Fact]
    public void MapOperation_WithOtherServiceException_ReturnsProviderException()
    {
        var mapped = AzureDevOpsExceptionMapper.MapOperation(
            new VssServiceException("Something else failed."),
            "ListRepositories");

        Assert.IsType<VcsProviderException>(mapped);
    }
}
