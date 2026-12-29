using System.Text.Json;
using Javbuddy.Startup.Api;
using Microsoft.AspNetCore.Http;

namespace Javbuddy.Tests.Startup;

public class ApiBindingErrorsTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("$", "")]
    [InlineData("$.status", "status")]
    [InlineData("$.movieIds[1]", "movieIds[1]")]
    public void FieldOf_DropsTheRoot(string? path, string field) =>
        Assert.Equal(field, ApiBindingErrors.FieldOf(path));

    // ASP.NET names an optional parameter's type "Nullable<int>", not "int?".
    [Theory]
    [InlineData("Nullable<int>", "a whole number")]
    [InlineData("int", "a whole number")]
    [InlineData("long", "a whole number")]
    [InlineData("short", "a whole number")]
    [InlineData("Nullable<double>", "a number")]
    [InlineData("float", "a number")]
    [InlineData("decimal", "a number")]
    [InlineData("Nullable<bool>", "true or false")]
    [InlineData("Nullable<DateTime>", "an ISO-8601 time")]
    [InlineData("DateTimeOffset", "an ISO-8601 time")]
    [InlineData("Nullable<DateOnly>", "a date (yyyy-mm-dd)")]
    [InlineData("Guid", "a GUID")]
    [InlineData("Nullable<TimeSpan>", "a valid value")]
    public void ToErrors_AQueryValueThatDoesntParse_NamesTheParameterAndWhatItTakes(string type, string expected)
    {
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException($"Failed to bind parameter \"{type} since\" from \"abc\"."));

        Assert.Equal([$"since must be {expected}; \"abc\" isn't."], errors["since"]);
    }

    [Fact]
    public void ToErrors_ABodyThatCantBeRead_IsTheBodysError()
    {
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Failed to read parameter \"FlagRequest request\" from the request body as JSON."));

        Assert.Equal(["The body must be a JSON object."], errors[""]);
    }

    [Fact]
    public void ToErrors_AMessageThatNamesNoParameter_IsPassedOn()
    {
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Unexpected end of request content."));

        Assert.Equal(["Unexpected end of request content."], errors[""]);
    }

    [Fact]
    public void ToErrors_AMissingRequiredParameter_NamesIt()
    {
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Required parameter \"string code\" was not provided from route."));

        Assert.Equal(["code is required."], errors["code"]);
    }

    [Fact]
    public void ToErrors_AnUnknownEnumName_KeepsTheContractsMessage()
    {
        var inner = new JsonException("The value must be one of wanted, got.", "$.status", 0, 12);
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Failed to read parameter \"MovieStatusRequest? request\" from the request body as JSON.", inner));

        Assert.Equal(["The value must be one of wanted, got."], errors["status"]);
    }

    [Fact]
    public void ToErrors_ASerializerTypeError_NamesNoDotNetType()
    {
        var inner = new JsonException("The JSON value could not be converted to System.Nullable`1[System.Boolean]. Path: $.value", "$.value", 0, 10);
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Failed to read parameter \"FlagRequest? request\" from the request body as JSON.", inner));

        Assert.Equal(["value has a value of the wrong type."], errors["value"]);
    }

    [Fact]
    public void ToErrors_MalformedJson_IsTheBodysError()
    {
        var inner = new JsonException("Expected depth to be zero at the end of the JSON payload.", "$.status", 0, 10);
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Failed to read parameter \"MovieStatusRequest? request\" from the request body as JSON.", inner));

        Assert.Equal(["The body isn't valid JSON."], errors[""]);
    }

    [Fact]
    public void ToResult_AnotherStatus_IsAPlainProblem()
    {
        var result = ApiBindingErrors.ToResult(new BadHttpRequestException("Expected a supported JSON media type but got \"text/plain\".", StatusCodes.Status415UnsupportedMediaType));

        var problem = Assert.IsType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>(result);
        Assert.Equal(StatusCodes.Status415UnsupportedMediaType, problem.StatusCode);
    }
}
