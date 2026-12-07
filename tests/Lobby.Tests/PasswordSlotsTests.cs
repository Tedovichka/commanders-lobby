using System.Net;
using System.Net.Http.Json;
using Lobby.Contracts;
using Lobby.Server;
using Microsoft.Extensions.DependencyInjection;

namespace Lobby.Tests;

/// <summary>
/// The slots for hashing passwords are a lobby service's own (PasswordSlots): two lobbies in one process, as the tests run
/// them, each have their four, and a lobby whose four are taken tells a sign-up to try again, as a real one does.
/// </summary>
public sealed class PasswordSlotsTests
{
    [Fact]
    public async Task EachLobbyHasItsOwnSlotsForPasswords()
    {
        await using var first = new LobbyFactory();
        await using var second = new LobbyFactory();
        PasswordSlots firstSlots = first.Services.GetRequiredService<PasswordSlots>();
        PasswordSlots secondSlots = second.Services.GetRequiredService<PasswordSlots>();
        Assert.NotSame(firstSlots, secondSlots);
        Assert.Equal((PasswordSlots.HashesAtOnce, PasswordSlots.HashesAtOnce), (firstSlots.Free, secondSlots.Free));

        // The first lobby's four are taken, as by a burst of logins: the second signs up all the same.
        var leases = new List<IDisposable>();
        for (int i = 0; i < PasswordSlots.HashesAtOnce; i++)
            leases.Add(Assert.IsAssignableFrom<IDisposable>(await firstSlots.TryTakeAsync()));
        Assert.Equal((0, PasswordSlots.HashesAtOnce), (firstSlots.Free, secondSlots.Free));
        Assert.NotEmpty((await second.RegisterAsync("SecondLobby")).Token);

        // The first tells a sign-up to try again once its while is over; with its slots back, it signs up.
        HttpResponseMessage busy = await first.CreateClient().PostAsJsonAsync(LobbyRoutes.Register, new RegisterRequest("FirstLobby", "correct horse"));
        Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode);
        foreach (IDisposable lease in leases)
            lease.Dispose();
        Assert.Equal(PasswordSlots.HashesAtOnce, firstSlots.Free);
        Assert.NotEmpty((await first.RegisterAsync("FirstLobby")).Token);
    }
}
