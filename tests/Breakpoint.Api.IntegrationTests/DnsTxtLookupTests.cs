using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Breakpoint.Api.Features.Targets;
using DnsClient;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>The real DNS client against a tiny DNS server on this machine (§18: nothing leaves it).</summary>
public sealed class DnsTxtLookupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Joins_the_parts_of_a_record_and_returns_every_record()
    {
        using var server = new FakeDnsServer(responseCode: 0, ["first-", "half"], ["second"]);

        Assert.Equal(["first-half", "second"], await Lookup(server).GetTxtAsync("_breakpoint-verify.example.com", Ct));
        Assert.Equal("_breakpoint-verify.example.com", server.LastName);
    }

    [Fact]
    public async Task An_unknown_name_has_no_records()
    {
        using var server = new FakeDnsServer(responseCode: 3);

        Assert.Empty(await Lookup(server).GetTxtAsync("nothing.example.com", Ct));
    }

    [Fact]
    public async Task A_failing_server_is_an_error_not_an_empty_answer()
    {
        using var server = new FakeDnsServer(responseCode: 2);

        await Assert.ThrowsAsync<DnsLookupException>(() => Lookup(server).GetTxtAsync("x.example.com", Ct));
    }

    [Fact]
    public async Task A_name_too_long_for_dns_is_an_error_too()
    {
        using var server = new FakeDnsServer(responseCode: 0);
        var host = string.Join('.', Enumerable.Repeat(new string('a', 60), 4)) + ".com";

        await Assert.ThrowsAsync<DnsLookupException>(() => Lookup(server).GetTxtAsync("_breakpoint-verify." + host, Ct));
    }

    [Fact]
    public async Task No_answer_is_an_error_that_does_not_name_our_dns_server()
    {
        using var silent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var lookup = new DnsTxtLookup(new LookupClient(DnsTxtLookup.Configure(new LookupClientOptions((IPEndPoint)silent.Client.LocalEndPoint!))));

        var error = await Assert.ThrowsAsync<DnsLookupException>(() => lookup.GetTxtAsync("x.example.com", Ct));

        Assert.DoesNotContain("127.0.0.1", error.Message, StringComparison.Ordinal);
    }

    private static DnsTxtLookup Lookup(FakeDnsServer server) =>
        new(new LookupClient(DnsTxtLookup.Configure(new LookupClientOptions(server.EndPoint))));

    /// <summary>Answers every question with the same records.</summary>
    private sealed class FakeDnsServer : IDisposable
    {
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));

        public FakeDnsServer(int responseCode, params string[][] records) => _ = ServeAsync(responseCode, records);

        public IPEndPoint EndPoint => (IPEndPoint)_udp.Client.LocalEndPoint!;

        public string? LastName { get; private set; }

        public void Dispose() => _udp.Dispose();

        private async Task ServeAsync(int responseCode, string[][] records)
        {
            try
            {
                while (true)
                {
                    var query = await _udp.ReceiveAsync();
                    await _udp.SendAsync(Answer(query.Buffer, responseCode, records), query.RemoteEndPoint);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
                // The test is over.
            }
        }

        private byte[] Answer(byte[] query, int responseCode, string[][] records)
        {
            var labels = new List<string>();
            var end = 12;
            for (; query[end] != 0; end += query[end] + 1)
            {
                labels.Add(Encoding.ASCII.GetString(query, end + 1, query[end]));
            }

            LastName = string.Join('.', labels);
            var answer = new List<byte>(query[..2]) { 0x81, (byte)(0x80 | responseCode), 0, 1, 0, (byte)records.Length, 0, 0, 0, 0 };
            answer.AddRange(query[12..(end + 5)]); // the question again
            foreach (var parts in records)
            {
                var data = parts.SelectMany(p => Encoding.ASCII.GetBytes(p).Prepend((byte)p.Length)).ToArray();
                var length = new byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)data.Length);
                answer.AddRange([0xC0, 12, 0, 16, 0, 1, 0, 0, 0, 60, .. length, .. data]); // name = pointer, TXT, IN, TTL 60
            }

            return [.. answer];
        }
    }
}
