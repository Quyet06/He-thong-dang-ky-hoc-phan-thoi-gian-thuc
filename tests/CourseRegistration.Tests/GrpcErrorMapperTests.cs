using Grpc.Core;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Registration.Api.Models;
using Registration.Api.Services;

namespace CourseRegistration.Tests;

public sealed class GrpcErrorMapperTests
{
    [Theory]
    [InlineData(StatusCode.InvalidArgument, "INVALID_REGISTRATION", 400)]
    [InlineData(StatusCode.NotFound, "COURSE_NOT_FOUND", 404)]
    [InlineData(StatusCode.AlreadyExists, "DUPLICATE_REGISTRATION", 409)]
    [InlineData(StatusCode.FailedPrecondition, "COURSE_FULL", 409)]
    [InlineData(StatusCode.DeadlineExceeded, "CAPACITY_SERVICE_TIMEOUT", 504)]
    [InlineData(StatusCode.Unavailable, "CAPACITY_SERVICE_UNAVAILABLE", 503)]
    public void ToHttpResult_MapsRpcStatusAndTrailerCodeCorrectly(
        StatusCode statusCode,
        string expectedCode,
        int expectedHttpStatus)
    {
        var trailers = new Metadata { { "error-code", expectedCode } };
        var rpcEx = new RpcException(new Status(statusCode, "Chi tiet loi"), trailers);

        var httpResult = GrpcErrorMapper.ToHttpResult(rpcEx, NullLogger.Instance);

        switch (expectedHttpStatus)
        {
            case 400:
                var badRequest = Assert.IsType<BadRequest<ApiError>>(httpResult);
                Assert.Equal(expectedCode, badRequest.Value!.Code);
                break;
            case 404:
                var notFound = Assert.IsType<NotFound<ApiError>>(httpResult);
                Assert.Equal(expectedCode, notFound.Value!.Code);
                break;
            case 409:
                var conflict = Assert.IsType<Conflict<ApiError>>(httpResult);
                Assert.Equal(expectedCode, conflict.Value!.Code);
                break;
            default:
                var json = Assert.IsType<JsonHttpResult<ApiError>>(httpResult);
                Assert.Equal(expectedHttpStatus, json.StatusCode);
                Assert.Equal(expectedCode, json.Value!.Code);
                break;
        }
    }
}
