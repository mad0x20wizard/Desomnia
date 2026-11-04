using MadWizard.Desomnia.Network.Capture;
using MadWizard.Desomnia.Network.Configuration;
using MadWizard.Desomnia.Network.Device;
using MadWizard.Desomnia.Network.Naming;
using MadWizard.Desomnia.Network.Naming.Options;
using MadWizard.Desomnia.Network.SleepProxy.Middleware.Registration;
using MadWizard.Desomnia.Network.SleepProxy.Protocol;
using MadWizard.Desomnia.Network.SleepProxy.Registration;
using Makaretu.Dns;
using Microsoft.Extensions.Logging.Abstractions;
using PacketDotNet;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace MadWizard.Desomnia.Network.Tests;

public class SleepProxyBufferTests
{
    [Fact]
    public void UnsupportedPrivateVersionReceivesOrdinaryDnsError()
    {
        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(SleepProxyWriterTests.Registration(), SleepProxyWriterTests.Proxy());

        message.Options.OfType<EdnsNetworkServiceInfoOption>().Single().Version = 99;

        var buffer = Buffer();

        buffer.Receive(message);

        Assert.Equal(0, buffer.Accepted);

        var response = Assert.Single(buffer.Responses);

        Assert.Equal(message.Id, response.Id);
        Assert.Equal(MessageStatus.FormatError, response.Status);
    }

    [Fact]
    public void ConflictingDuplicatePageFailsBeforeRegistration()
    {
        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(SleepProxyWriterTests.Registration(), SleepProxyWriterTests.Proxy());

        message.Options.OfType<EdnsPagingOption>().Single().Count = 2;

        var buffer = Buffer();

        buffer.Receive(message);
        message.Options.OfType<EdnsNetworkServiceInfoOption>().Single().Name = "changed";
        buffer.Receive(message);

        Assert.Equal(0, buffer.Accepted);
        Assert.Equal(MessageStatus.FormatError, Assert.Single(buffer.Responses).Status);
    }

    [Fact]
    public void RegistrationIdsSeparateConcurrentBurstsAndRetriesGetAResponse()
    {
        var reg = SleepProxyWriterTests.Registration();

        for (int i = 0; i < 8; i++)
            reg.Services.Add(new() { Name = "service" + i, Port = (ushort)(1000 + i) });

        var pages = MTUSleepProxyMessageSplitter.Split(SleepProxyRegistrationFormat.BuildUpdateMessage(reg, SleepProxyWriterTests.Proxy()), 550);
        var other = pages.Select(SleepProxyWriterTests.RoundTrip).ToArray();
        var identity = Guid.NewGuid().ToByteArray();

        foreach (var page in other)
            page.Options.OfType<EdnsPagingOption>().Single().RegistrationId = identity;

        var buffer = Buffer();

        buffer.Receive(pages[0]);
        buffer.Receive(other[0]);

        foreach (var page in pages.Skip(1))
            buffer.Receive(page);

        foreach (var page in other.Skip(1))
            buffer.Receive(page);

        Assert.Equal(2, buffer.Accepted);
        Assert.Equal(2, buffer.Responses.Count);

        foreach (var page in pages)
            buffer.Receive(page);

        Assert.Equal(3, buffer.Responses.Count);
    }

    [Fact]
    public void LogicalRegistrationCanExceedOneDatagramWhenPagingIsAvailable()
    {
        var reg = SleepProxyWriterTests.Registration();

        for (int i = 0; i < 180; i++)
            reg.Services.Add(new()
            {
                Name = new string('a', 500) + i,
                ServiceName = "test" + i,
                Port = (ushort)(1000 + i)
            });

        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(reg, SleepProxyWriterTests.Proxy());
        var pages = MTUSleepProxyMessageSplitter.Split(message, 1400);

        Assert.True(pages.Sum(page => page.ToByteArray().Length) > 65535);

        var burst = new SleepProxyRegistrationMessageBurst(pages);
        var received = (SleepProxyRegistration)burst.Merge();

        Assert.Equal(reg.Services.Count, received.Services.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FragmentedRegistrationIsProcessedOnceAndRepliedToThroughCapture(bool ipv6)
    {
        var options = new NetworkMonitorConfig().MakeReassemblyOptions();
        using IPReassembly reassembler = ipv6
            ? new IPv6Reassembly(options) { Logger = NullLogger<IPReassembly>.Instance }
            : new IPv4Reassembly(options) { Logger = NullLogger<IPReassembly>.Instance };
        var pipeline = new CapturePipeline([reassembler]) { Logger = NullLogger<CapturePipeline>.Instance };
        var buffer = Buffer();
        var message = SleepProxyRegistrationFormat.BuildUpdateMessage(SleepProxyWriterTests.Registration(), SleepProxyWriterTests.Proxy());
        var udp = new UdpPacket(50000, 5353) { PayloadData = message.ToByteArray() }.Bytes;

        Assert.Null(pipeline.TryCapturePacket(IPReassemblyTests.Fragment(ipv6, udp, 16, udp.Length - 16, false)));
        Assert.Equal(0, buffer.Accepted);
        Assert.Empty(buffer.Responses);

        var capture = Assert.IsType<FragmentedIPCapture>(pipeline.TryCapturePacket(
            IPReassemblyTests.Fragment(ipv6, udp, 0, 16, true)));
        ((INetworkService)buffer).ProcessCapture(capture);

        Assert.Equal(1, buffer.Accepted);
        Assert.Equal(message.Id, Assert.Single(buffer.Responses).Id);
        var response = Assert.Single(buffer.Frames);
        Assert.Equal(capture.SourcePhysicalAddress, response.DestinationHardwareAddress);
        Assert.Equal(capture.SourceEndPoint!.Address, response.Extract<IPPacket>().DestinationAddress);
        Assert.Equal(capture.TargetEndPoint!.Address, response.Extract<IPPacket>().SourceAddress);
        Assert.Equal((ushort)50000, response.Extract<UdpPacket>().DestinationPort);
        Assert.Equal((ushort)5353, response.Extract<UdpPacket>().SourcePort);
    }

    private static RecordingBuffer Buffer()
    {
        var device = (NetworkDevice)RuntimeHelpers.GetUninitializedObject(typeof(NetworkDevice));
        typeof(NetworkDevice).GetField("<Interface>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(device, new FakeNetworkInterface("test") { PhysicalAddress = FilterParserPackets.WatchedMac });

        return new()
        {
            Device = device,
            WireLogger = NullLogger<DNSService>.Instance,
            Extensions = SleepProxyExtensionRegistry.Default,
            Network = null!
        };
    }

    private sealed class RecordingBuffer() : SleepProxyRegistrationBuffer(5353)
    {
        public int Accepted { get; private set; }
        public List<Message> Responses { get; } = [];
        public List<EthernetPacket> Frames { get; } = [];

        public void Receive(Message message) => ((INetworkService)this).ProcessCapture(
            FilterParserPackets.Transport(new UdpPacket(50000, 5353) { PayloadData = message.ToByteArray() }, false, false));

        protected override void RespondWith(DNSQuery query, EthernetPacket packet)
        {
            Frames.Add(packet);
            Responses.Add((Message)new Message().Read(packet.Extract<UdpPacket>().PayloadData));
        }

        protected override void ProcessRegistration(DNSUpdate update, SleepProxyRegistration registration)
        {
            Accepted++;
            update.AnswerWithLease(TimeSpan.FromMinutes(5));
            RespondTo(update);
        }
    }
}
