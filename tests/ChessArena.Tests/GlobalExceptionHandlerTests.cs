namespace ChessArena.Tests;

using System.Text.Json;
using ChessArena.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

public class GlobalExceptionHandlerTests
{
    [Theory]
    [InlineData(typeof(ArgumentException), 400, "Invalid Request")]
    [InlineData(typeof(UnauthorizedAccessException), 401, "Unauthorized")]
    [InlineData(typeof(KeyNotFoundException), 404, "Resource Not Found")]
    [InlineData(typeof(InvalidOperationException), 500, "Internal Server Error")]
    public async Task TryHandleAsync_MapsExceptionToProblemDetails(
        Type exceptionType,
        int expectedStatus,
        string expectedTitle
    )
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var http = new DefaultHttpContext();
        http.Response.Body = new MemoryStream();
        var exception = (Exception)Activator.CreateInstance(exceptionType, "boom")!;

        bool handled = await handler.TryHandleAsync(http, exception, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(expectedStatus, http.Response.StatusCode);
        http.Response.Body.Position = 0;
        var body = await JsonSerializer.DeserializeAsync<JsonElement>(http.Response.Body);
        Assert.Equal(expectedStatus, body.GetProperty("status").GetInt32());
        Assert.Equal(expectedTitle, body.GetProperty("title").GetString());
        Assert.Equal("boom", body.GetProperty("detail").GetString());
    }
}
