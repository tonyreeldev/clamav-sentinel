using ClamAVSentinel.Core.Protection;
using Microsoft.Extensions.Time.Testing;

namespace ClamAVSentinel.Core.Tests.Protection;

public class ProtectionMonitorTests
{
    private static readonly ProtectionStatus On = new()
    {
        Products = [new AntivirusProduct("Microsoft Defender Antivirus", true, true, true, IsDefender: true)],
        Source = "prueba",
    };

    private static readonly ProtectionStatus RealTimeOff = new()
    {
        Products = [new AntivirusProduct("Microsoft Defender Antivirus", true, false, true, IsDefender: true)],
        Source = "prueba",
    };

    private static readonly ProtectionStatus Off = new()
    {
        Products = [new AntivirusProduct("Microsoft Defender Antivirus", false, false, true, IsDefender: true)],
        Source = "prueba",
    };

    /// <summary>Sonda falsa: devuelve en orden los estados encolados; el último se repite.</summary>
    private sealed class FakeProbe(params ProtectionStatus[] statuses) : IProtectionProbe
    {
        private readonly Queue<ProtectionStatus> _queue = new(statuses);
        private ProtectionStatus _last = ProtectionStatus.Unknown("vacía");

        public int Calls { get; private set; }

        public Exception? Throw { get; set; }

        public void Enqueue(params ProtectionStatus[] statuses)
        {
            foreach (var s in statuses)
                _queue.Enqueue(s);
        }

        public Task<ProtectionStatus> ProbeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Throw is not null)
                throw Throw;
            if (_queue.Count > 0)
                _last = _queue.Dequeue();
            return Task.FromResult(_last);
        }
    }

    private sealed class Recorder
    {
        public List<ProtectionTransitionEventArgs> Lost { get; } = [];
        public List<ProtectionTransitionEventArgs> Restored { get; } = [];
        public List<ProtectionStatusChangedEventArgs> Changed { get; } = [];

        public Recorder(ProtectionMonitor monitor)
        {
            monitor.ProtectionLost += (_, e) => Lost.Add(e);
            monitor.ProtectionRestored += (_, e) => Restored.Add(e);
            monitor.StatusChanged += (_, e) => Changed.Add(e);
        }
    }

    private static async Task PollAll(ProtectionMonitor monitor, int times)
    {
        for (var i = 0; i < times; i++)
            await monitor.PollNowAsync();
    }

    [Fact]
    public async Task UnaSolaAlertaPorCaida_YOtraAlVolverACaerTrasRecuperarse()
    {
        using var monitor = new ProtectionMonitor(new FakeProbe(On, On, Off, Off, Off, On, On, RealTimeOff, Off));
        var rec = new Recorder(monitor);

        await PollAll(monitor, 9);

        Assert.Equal(2, rec.Lost.Count);
        Assert.Single(rec.Restored);
        Assert.Equal(["Microsoft Defender Antivirus"], rec.Lost[0].ProductNames);
        Assert.Equal(["Microsoft Defender Antivirus"], rec.Restored[0].ProductNames);
    }

    [Fact]
    public async Task PerderSoloElTiempoReal_CuentaComoCaida()
    {
        using var monitor = new ProtectionMonitor(new FakeProbe(On, RealTimeOff, RealTimeOff));
        var rec = new Recorder(monitor);

        await PollAll(monitor, 3);

        Assert.Single(rec.Lost);
    }

    [Fact]
    public async Task SiArrancaSinProteccion_NoAvisaDeCaida()
    {
        using var monitor = new ProtectionMonitor(new FakeProbe(Off, Off, On));
        var rec = new Recorder(monitor);

        await PollAll(monitor, 3);

        Assert.Empty(rec.Lost);
        Assert.Single(rec.Restored);
    }

    [Fact]
    public async Task SondeoSinDatos_NoEsCaidaNiRecuperacion()
    {
        var unknown = ProtectionStatus.Unknown("x", "WMI no respondió");
        using var monitor = new ProtectionMonitor(new FakeProbe(On, unknown, On, unknown, Off));
        var rec = new Recorder(monitor);

        await PollAll(monitor, 5);

        Assert.Single(rec.Lost);
        Assert.Empty(rec.Restored);
    }

    [Fact]
    public async Task ExcepcionDeLaSonda_QuedaComoDesconocido()
    {
        var probe = new FakeProbe(On);
        using var monitor = new ProtectionMonitor(probe);
        var rec = new Recorder(monitor);
        await monitor.PollNowAsync();

        probe.Throw = new InvalidOperationException("roto");
        var status = await monitor.PollNowAsync();

        Assert.True(status.IsUnknown);
        Assert.Equal("roto", status.Error);
        Assert.Empty(rec.Lost);
    }

    [Fact]
    public async Task StatusChanged_SoloCuandoCambia()
    {
        using var monitor = new ProtectionMonitor(new FakeProbe(On, On, Off, Off));
        var rec = new Recorder(monitor);

        await PollAll(monitor, 4);

        Assert.Equal(2, rec.Changed.Count);
        Assert.Null(rec.Changed[0].Previous);
        Assert.Equal(On, rec.Changed[1].Previous);
        Assert.Equal(Off, monitor.Current);
    }

    [Fact]
    public void EstadosConLosMismosDatos_SonIguales()
    {
        var copy = new ProtectionStatus
        {
            Products = [new AntivirusProduct("Microsoft Defender Antivirus", true, true, true, IsDefender: true)],
            Source = "prueba",
        };

        Assert.Equal(On, copy);
        Assert.NotEqual(On, Off);
    }

    [Fact]
    public void Start_SondeaAlInstanteYLuegoCadaIntervalo()
    {
        var time = new FakeTimeProvider();
        var probe = new FakeProbe(On);
        using var monitor = new ProtectionMonitor(probe, TimeSpan.FromSeconds(60), time);

        monitor.Start();
        Assert.Equal(1, probe.Calls);

        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, probe.Calls);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, probe.Calls);

        time.Advance(TimeSpan.FromSeconds(120));
        Assert.Equal(4, probe.Calls);

        monitor.Stop();
        time.Advance(TimeSpan.FromSeconds(600));
        Assert.Equal(4, probe.Calls);
    }

    [Fact]
    public void Temporizador_AlertaUnaVezPorCaida()
    {
        var time = new FakeTimeProvider();
        using var monitor = new ProtectionMonitor(new FakeProbe(On, Off, Off, Off, On, Off), TimeSpan.FromSeconds(60), time);
        var rec = new Recorder(monitor);

        monitor.Start();
        for (var i = 0; i < 5; i++)
            time.Advance(TimeSpan.FromSeconds(60));

        Assert.Equal(2, rec.Lost.Count);
        Assert.Single(rec.Restored);
    }

    [Fact]
    public void Constructor_RechazaIntervaloNoPositivo()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ProtectionMonitor(new FakeProbe(On), TimeSpan.Zero));
    }

    [Fact]
    public async Task TrasDispose_PollNowAsyncLanza()
    {
        var monitor = new ProtectionMonitor(new FakeProbe(On));
        monitor.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => monitor.PollNowAsync());
    }
}
