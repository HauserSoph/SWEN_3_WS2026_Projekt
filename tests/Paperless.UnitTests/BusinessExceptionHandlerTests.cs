using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Paperless.Api.Errors;
using Paperless.Api.Messaging;
using Paperless.Business;

namespace Paperless.UnitTests;

public class BusinessExceptionHandlerTests
{
    [Theory]
    [InlineData(true, StatusCodes.Status400BadRequest)]
    [InlineData(false, StatusCodes.Status404NotFound)]
    public async Task TryHandleAsync_ReturnsStatusForBusinessError(bool invalid, int expectedStatus)
    {
        BusinessExceptionHandler handler = new BusinessExceptionHandler(NullLogger<BusinessExceptionHandler>.Instance);
        DefaultHttpContext context = new DefaultHttpContext();
        using MemoryStream body = new MemoryStream();
        context.Response.Body = body;
        Exception exception = invalid
            ? new BusinessValidationException("Title is required.")
            : new DocumentNotFoundException(Guid.NewGuid());

        Assert.True(await handler.TryHandleAsync(context, exception, CancellationToken.None));
        Assert.Equal(expectedStatus, context.Response.StatusCode);
        body.Position = 0;
        using StreamReader reader = new StreamReader(body);
        Assert.Contains(exception.Message, await reader.ReadToEndAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TryHandleAsync_Returns503ForUnavailableDependency(bool search)
    {
        BusinessExceptionHandler handler = new(NullLogger<BusinessExceptionHandler>.Instance);
        DefaultHttpContext context = new();
        using MemoryStream body = new();
        context.Response.Body = body;
        Exception exception = search
            ? new DocumentSearchUnavailableException(new HttpRequestException("Internal host"))
            : new DocumentUploadQueueUnavailableException(new IOException("Internal host"));

        Assert.True(await handler.TryHandleAsync(context, exception, CancellationToken.None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        body.Position = 0;
        using StreamReader reader = new(body);
        Assert.DoesNotContain("Internal host", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task TryHandleAsync_LeavesUnexpectedErrorForDefaultHandler()
    {
        BusinessExceptionHandler handler = new BusinessExceptionHandler(NullLogger<BusinessExceptionHandler>.Instance);
        Assert.False(await handler.TryHandleAsync(
            new DefaultHttpContext(), new IOException("Unexpected error"), CancellationToken.None));
    }
}
