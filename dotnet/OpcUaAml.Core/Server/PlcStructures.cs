// The structures of the PLC-like plant (PlcProfile.Structures): the date and
// time of an S7 (DTL) and a UDT of a station's status with a DTL inside. The
// server has no .NET class for them; it writes their binary encoding itself,
// field by field (OPC 10000-6 5.2.6), and describes them by a
// DataTypeDefinition (OPC 10000-3 5.8.3), from which a client with a complex
// type system builds them.

using Opc.Ua;

namespace OpcUaAml.Server;

internal static class PlcStructures
{
    private static StructureField Field(string name, NodeId type) =>
        new() { Name = name, DataType = type, ValueRank = ValueRanks.Scalar, IsOptional = false };

    /// <summary>DTL as an S7 declares it: year to nanosecond.</summary>
    public static StructureFieldCollection DtlFields => new()
    {
        Field("YEAR", DataTypeIds.UInt16), Field("MONTH", DataTypeIds.Byte), Field("DAY", DataTypeIds.Byte),
        Field("WEEKDAY", DataTypeIds.Byte), Field("HOUR", DataTypeIds.Byte), Field("MINUTE", DataTypeIds.Byte),
        Field("SECOND", DataTypeIds.Byte), Field("NANOSECOND", DataTypeIds.UInt32),
    };

    /// <summary>The UDT StationStatus: running, mode, cycles, cycle time, message, end of the last cycle.</summary>
    public static StructureFieldCollection StatusFields(DataTypeState dtl) => new()
    {
        Field("Running", DataTypeIds.Boolean), Field("Mode", DataTypeIds.Int16), Field("CycleCount", DataTypeIds.UInt32),
        Field("CycleTime", DataTypeIds.Double), Field("Message", DataTypeIds.String), Field("LastCycleEnd", dtl.NodeId),
    };

    /// <summary>The body of a DTL.</summary>
    public static byte[] Dtl(IServiceMessageContext context, DateTime time)
    {
        using var encoder = new BinaryEncoder(context);
        WriteDtl(encoder, time);
        return encoder.CloseAndReturnBuffer();
    }

    /// <summary>The body of a StationStatus; its DTL is written inline, as a field of a structure is.</summary>
    public static byte[] Status(IServiceMessageContext context, bool running, short mode, uint cycles, double cycleTime, string message, DateTime lastCycleEnd)
    {
        using var encoder = new BinaryEncoder(context);
        encoder.WriteBoolean(null, running);
        encoder.WriteInt16(null, mode);
        encoder.WriteUInt32(null, cycles);
        encoder.WriteDouble(null, cycleTime);
        encoder.WriteString(null, message);
        WriteDtl(encoder, lastCycleEnd);
        return encoder.CloseAndReturnBuffer();
    }

    private static void WriteDtl(BinaryEncoder encoder, DateTime time)
    {
        time = time.ToUniversalTime();
        encoder.WriteUInt16(null, (ushort)time.Year);
        encoder.WriteByte(null, (byte)time.Month);
        encoder.WriteByte(null, (byte)time.Day);
        // The S7 counts Sunday as 1.
        encoder.WriteByte(null, (byte)((int)time.DayOfWeek + 1));
        encoder.WriteByte(null, (byte)time.Hour);
        encoder.WriteByte(null, (byte)time.Minute);
        encoder.WriteByte(null, (byte)time.Second);
        encoder.WriteUInt32(null, (uint)(time.Ticks % TimeSpan.TicksPerSecond * 100));
    }
}
