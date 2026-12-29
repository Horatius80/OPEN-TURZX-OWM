// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections;
using System.Reflection;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// T30a protocol round-trip for the additive "volts" list on FanResponse (Version stays 1).
// HelperVolt and FanResponse.Volts exist (bdbe6fa, GREEN); still resolved at runtime to keep the test compile-independent.
public sealed class HelperVoltProtocolTests
{
    private static Type VoltType()
    {
        var t = typeof(FanResponse).Assembly.GetType("OpenTurzx.Core.Helper.HelperVolt");
        Assert.NotNull(t);
        return t!;
    }

    private static PropertyInfo VoltsProperty()
    {
        var p = typeof(FanResponse).GetProperty("Volts");
        Assert.NotNull(p);
        return p!;
    }

    private static (string Id, string Name, double? Volts)[] ReadVolts(FanResponse response)
    {
        var collection = VoltsProperty().GetValue(response);
        Assert.NotNull(collection);
        var list = new System.Collections.Generic.List<(string, string, double?)>();
        foreach (var item in (IEnumerable)collection!)
        {
            var t = item!.GetType();
            list.Add((
                (string)t.GetProperty("Id")!.GetValue(item)!,
                (string)t.GetProperty("Name")!.GetValue(item)!,
                (double?)t.GetProperty("Volts")!.GetValue(item)));
        }
        return list.ToArray();
    }

    [Fact]
    public void T30a_FanResponse_VoltsRoundTrip_SerializesAndParsesVolts()
    {
        var volt = Activator.CreateInstance(VoltType())!;
        VoltType().GetProperty("Id")!.SetValue(volt, "/lpc/it8689e/0/voltage/0");
        VoltType().GetProperty("Name")!.SetValue(volt, "+12V");
        VoltType().GetProperty("Volts")!.SetValue(volt, 12.25);
        var array = Array.CreateInstance(VoltType(), 1);
        array.SetValue(volt, 0);

        var original = new FanResponse { Driver = "ok" };
        VoltsProperty().SetValue(original, array);

        var json = HelperProtocol.ToJson(original);
        Assert.Contains("\"volts\"", json);

        var back = HelperProtocol.FromJson<FanResponse>(json);
        var v = Assert.Single(ReadVolts(back));
        Assert.Equal("/lpc/it8689e/0/voltage/0", v.Id);
        Assert.Equal("+12V", v.Name);
        Assert.Equal(12.25, v.Volts!.Value, 3);
    }

    [Fact]
    public void T30a_FanResponse_JsonWithVolts_ParsesVoltsAndFans()
    {
        const string json =
            "{\"v\":1,\"id\":7,\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\"," +
            "\"fans\":[{\"id\":\"/lpc/it8689e/0/fan/0\",\"name\":\"CPU Fan\",\"rpm\":1503}]," +
            "\"volts\":[{\"id\":\"/lpc/it8689e/0/voltage/0\",\"name\":\"+12V\",\"v\":12.1}]}";

        var back = HelperProtocol.FromJson<FanResponse>(json);

        Assert.Single(back.Fans);
        var v = Assert.Single(ReadVolts(back));
        Assert.Equal("+12V", v.Name);
        Assert.Equal(12.1, v.Volts!.Value, 3);
    }

    [Fact]
    public void T30a_FanResponse_JsonVoltNull_StaysNull_NotZero()
    {
        const string json =
            "{\"v\":1,\"id\":7,\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\"," +
            "\"volts\":[{\"id\":\"/lpc/it8689e/0/voltage/0\",\"name\":\"+12V\",\"v\":null}]}";

        var back = HelperProtocol.FromJson<FanResponse>(json);

        var v = Assert.Single(ReadVolts(back));
        Assert.Null(v.Volts);
    }

    [Fact]
    public void T30a_FanResponse_JsonWithoutVolts_ParsesFans_AndVoltsEmptyNotNull()
    {
        const string json =
            "{\"v\":1,\"id\":7,\"ok\":true,\"code\":\"ok\",\"driver\":\"ok\"," +
            "\"fans\":[{\"id\":\"/lpc/it8689e/0/fan/0\",\"name\":\"CPU Fan\",\"rpm\":1503}]}";

        var back = HelperProtocol.FromJson<FanResponse>(json);

        var fan = Assert.Single(back.Fans);
        Assert.Equal(1503, fan.Rpm);
        Assert.Empty(ReadVolts(back));
    }

    [Fact]
    public void T30a_ProtocolVersion_StaysOne()
    {
        Assert.Equal(1, HelperProtocol.Version);
    }
}
