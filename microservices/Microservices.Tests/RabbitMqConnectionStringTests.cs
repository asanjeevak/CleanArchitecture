using RabbitMQ.Client;
using Xunit;

namespace Microservices.Tests;

public sealed class RabbitMqConnectionStringTests
{
    [Fact]
    public void Uri_encoded_password_round_trips_reserved_characters()
    {
        const string password = "p@ss:/+%?#= value";
        var encodedPassword = Uri.EscapeDataString(password);
        var uri = new Uri($"amqp://microservices:{encodedPassword}@rabbitmq:5672");
        var factory = new ConnectionFactory { Uri = uri };

        Assert.Equal("rabbitmq", factory.HostName);
        Assert.Equal(5672, factory.Port);
        Assert.Equal("microservices", factory.UserName);
        Assert.Equal(password, factory.Password);
    }
}