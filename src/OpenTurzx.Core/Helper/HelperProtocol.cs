// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP3 (envelope) and HLP4 (message schema). Field names are wire names; do not rename.
public static class HelperProtocol
{
    public const int Version = 1;

    public static IReadOnlyList<int> SupportedVersions { get; } = new[] { Version };

    public static string ToJson<T>(T message) =>
        JsonSerializer.Serialize(message, typeof(T), HelperJsonContext.Default);

    public static T FromJson<T>(string json) =>
        (T?)JsonSerializer.Deserialize(json, typeof(T), HelperJsonContext.Default)
        ?? throw new JsonException("Null JSON document.");

    // Returns null when the request's "v" equals Version; otherwise the bad-version reply (HLP3).
    public static BadVersionResponse? CheckVersion(ReadOnlyMemory<byte> payload)
    {
        var v = -1;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("v", out var p)
                && p.ValueKind == JsonValueKind.Number
                && p.TryGetInt32(out var n))
            {
                v = n;
            }
        }
        catch (JsonException)
        {
        }

        return v == Version
            ? null
            : new BadVersionResponse { Ok = false, Code = HelperCodes.BadVersion, Supported = new[] { Version } };
    }
}

// HLP4 error codes.
public static class HelperCodes
{
    public const string Ok = "ok";
    public const string BadVersion = "bad-version";
    public const string BadRequest = "bad-request";
    public const string NotGreeted = "not-greeted";
    public const string BadNonce = "bad-nonce";
    public const string FrameTooLarge = "frame-too-large";
    public const string NeedsAdmin = "needs-admin";
    public const string SessionError = "session-error";
    public const string UnsupportedOs = "unsupported-os";
    public const string Busy = "busy";
    public const string Internal = "internal";
}

public abstract class HelperRequest
{
    [JsonPropertyName("v")]
    public int V { get; set; } = HelperProtocol.Version;

    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;
}

public sealed class HelloRequest : HelperRequest
{
    public HelloRequest() => Type = "hello";

    [JsonPropertyName("nonce")]
    public string Nonce { get; set; } = string.Empty;
}

public sealed class StatusRequest : HelperRequest
{
    public StatusRequest() => Type = "status";
}

public sealed class StartRequest : HelperRequest
{
    public StartRequest() => Type = "start";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = string.Empty;
}

public sealed class StopRequest : HelperRequest
{
    public StopRequest() => Type = "stop";
}

public sealed class FpsRequest : HelperRequest
{
    public FpsRequest() => Type = "fps";

    [JsonPropertyName("pid")]
    public int Pid { get; set; }
}

public sealed class HeartbeatRequest : HelperRequest
{
    public HeartbeatRequest() => Type = "heartbeat";
}

// S26 / HLP4 additive request: cached fan readings.
public sealed class FanRequest : HelperRequest
{
    public FanRequest() => Type = "fans";
}

public sealed class HelperFan
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("rpm")]
    public int? Rpm { get; set; }
}

public sealed class HelperVolt
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("v")]
    public double? Volts { get; set; }
}

public sealed class HelperSensor
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("unit")]
    public string Unit { get; set; } = string.Empty;

    [JsonPropertyName("v")]
    public double? Value { get; set; }
}

// driver: "ok" | "missing" | "error".
public sealed class FanResponse : HelperResponse
{
    [JsonPropertyName("driver")]
    public string Driver { get; set; } = "ok";

    [JsonPropertyName("fans")]
    public IReadOnlyList<HelperFan> Fans { get; set; } = Array.Empty<HelperFan>();

    [JsonPropertyName("volts")]
    public IReadOnlyList<HelperVolt> Volts { get; set; } = Array.Empty<HelperVolt>();

    [JsonPropertyName("cpuTemp")]
    public double? CpuTemp { get; set; }

    [JsonPropertyName("cpuPower")]
    public double? CpuPower { get; set; }

    [JsonPropertyName("sensors")]
    public IReadOnlyList<HelperSensor> Sensors { get; set; } = Array.Empty<HelperSensor>();
}

// Seam: one fan reading (may block); called only from the helper's worker thread.
public interface IFanReader
{
    FanResponse Read();
}

// Common response envelope: {"v","id","ok","code"}. Used by start, stop and heartbeat.
public class HelperResponse
{
    [JsonPropertyName("v")]
    public int V { get; set; } = HelperProtocol.Version;

    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("code")]
    public string Code { get; set; } = HelperCodes.Ok;
}

public sealed class HelloResponse : HelperResponse
{
    [JsonPropertyName("helperPid")]
    public int HelperPid { get; set; }

    [JsonPropertyName("nonce")]
    public string Nonce { get; set; } = string.Empty;

    [JsonPropertyName("protocol")]
    public int Protocol { get; set; }

    [JsonPropertyName("build")]
    public string Build { get; set; } = string.Empty;
}

public sealed class StatusResponse : HelperResponse
{
    [JsonPropertyName("session")]
    public string Session { get; set; } = "none";

    [JsonPropertyName("etw")]
    public string Etw { get; set; } = "ok";
}

public sealed class FpsResponse : HelperResponse
{
    [JsonPropertyName("pid")]
    public int Pid { get; set; }

    [JsonPropertyName("fps")]
    public double? Fps { get; set; }

    [JsonPropertyName("state")]
    public string State { get; set; } = "ok";

    [JsonPropertyName("seq")]
    public int Seq { get; set; }
}

// Version-mismatch reply: {"ok":false,"code":"bad-version","supported":[1]}, then the pipe closes.
public sealed class BadVersionResponse
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("code")]
    public string Code { get; set; } = HelperCodes.BadVersion;

    [JsonPropertyName("supported")]
    public int[] Supported { get; set; } = Array.Empty<int>();
}

[JsonSerializable(typeof(HelloRequest))]
[JsonSerializable(typeof(StatusRequest))]
[JsonSerializable(typeof(StartRequest))]
[JsonSerializable(typeof(StopRequest))]
[JsonSerializable(typeof(FpsRequest))]
[JsonSerializable(typeof(HeartbeatRequest))]
[JsonSerializable(typeof(FanRequest))]
[JsonSerializable(typeof(FanResponse))]
[JsonSerializable(typeof(HelperResponse))]
[JsonSerializable(typeof(HelloResponse))]
[JsonSerializable(typeof(StatusResponse))]
[JsonSerializable(typeof(FpsResponse))]
[JsonSerializable(typeof(BadVersionResponse))]
internal sealed partial class HelperJsonContext : JsonSerializerContext
{
}
