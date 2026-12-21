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

    [Fact]
    public void ToErrors_AQueryValueThatDoesntParse_NamesTheParameter()
    {
        var errors = ApiBindingErrors.ToErrors(new BadHttpRequestException("Failed to bind parameter \"int? take\" from \"abc\"."));

        Assert.Equal(["take must be a whole number; \"abc\" isn't."], errors["take"]);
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
