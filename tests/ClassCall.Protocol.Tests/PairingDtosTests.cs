using ClassCall.Protocol.Dtos;

namespace ClassCall.Protocol.Tests;

public sealed class PairingDtosTests
{
    [Fact]
    public void Revoke_RequestAndResponse_RoundTripWithStableMessageType()
    {
        Assert.Equal("revoke", MessageTypes.Revoke);

        var requestEnvelope = ProtocolEnvelope.Create(
            MessageTypes.Revoke,
            new RevokeRequestDto("office-1", "secret-token"),
            "request-1");
        var request = requestEnvelope.GetPayload<RevokeRequestDto>();
        Assert.Equal("office-1", request.ServerId);
        Assert.Equal("secret-token", request.Token);

        var responseEnvelope = ProtocolEnvelope.Create(
            MessageTypes.Revoke,
            new RevokeResponseDto(true, "revoked"),
            requestEnvelope.RequestId);
        var response = responseEnvelope.GetPayload<RevokeResponseDto>();
        Assert.True(response.Success);
        Assert.Equal("revoked", response.Message);
    }
}
