using System.IO.Pipes;
using System.Text;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Cvars;

namespace HumanBots;

public sealed partial class HumanBotsPlugin
{
    private CancellationTokenSource? _voiceOrderStop;
    private (string Text, long At)? _voiceOrder;
    private long? _voiceOrderLastAt;
    private readonly object _voiceOrderSync = new();

    private void StartVoiceOrders()
    {
        if (!OperatingSystem.IsWindows()
            || !Guid.TryParseExact(Environment.GetEnvironmentVariable("HUMANBOTS_VOICE_SESSION"), "N", out var session)) return;
        _voiceOrderStop = new CancellationTokenSource();
        var token = _voiceOrderStop.Token;
        _ = Task.Run(() => ReadVoiceOrders(session.ToString("N"), token));
        AddTimer(.2f, HandleVoiceOrder, CounterStrikeSharp.API.Modules.Timers.TimerFlags.REPEAT);
    }

    private async Task ReadVoiceOrders(string session, CancellationToken stop)
    {
        try
        {
            using var pipe = new NamedPipeServerStream("humanbots-order-" + session, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var buffer = new byte[24];
            while (!stop.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(stop);
                using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
                read.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    int length = await pipe.ReadAtLeastAsync(buffer, buffer.Length, false, read.Token);
                    if (length is > 0 and < 24)
                    {
                        string text = Encoding.ASCII.GetString(buffer, 0, length);
                        if (VoiceOrderRules.IsCommand(text))
                            lock (_voiceOrderSync) _voiceOrder = (text, Environment.TickCount64);
                    }
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                catch (IOException) { }
                finally { pipe.Disconnect(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void HandleVoiceOrder()
    {
        (string Text, long At)? message;
        lock (_voiceOrderSync)
        {
            message = _voiceOrder;
            _voiceOrder = null;
        }
        if (message is not { } order || !VoiceOrderRules.Accept(Environment.TickCount64, order.At, _voiceOrderLastAt)
            || ConVar<bool>.Find("sv_lan")?.Value != true) return;
        var caller = Utilities.GetPlayerFromSlot(0);
        if (caller is not { IsValid: true, IsBot: false } || !IsLoopback(caller.IpAddress)) return;
        if (!IsLivingHuman(caller))
        {
            Tell(caller, "voice: team orders need a living player on T or CT");
            return;
        }
        if (order.Text == "?")
        {
            Tell(caller, "voice: command not recognized");
            return;
        }
        _voiceOrderLastAt = Environment.TickCount64;
        var words = order.Text.Split(' ');
        string answer = HandleOrderCommand(caller, words[0], words.Length == 2 ? words[1] : null) ?? "roger";
        Tell(caller, $"voice: {answer}");
    }
}
