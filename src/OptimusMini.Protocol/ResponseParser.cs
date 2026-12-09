namespace OptimusMini.Protocol;

public abstract record DeviceMessage;
public sealed record Acknowledgement(byte Checksum) : DeviceMessage;
public sealed record KeyPressed(int Key) : DeviceMessage;
public sealed record DeviceId(ushort Value) : DeviceMessage;

/// <summary>Single-reader incremental parser. Payload bytes never act as message headers.</summary>
public sealed class ResponseParser
{
    private int _type = -1;
    private int _idHigh = -1;
    public bool HasPartialMessage => _type != -1;

    public IReadOnlyList<DeviceMessage> Feed(ReadOnlySpan<byte> bytes)
    {
        var messages = new List<DeviceMessage>();
        foreach (var value in bytes)
        {
            if (_type == -1)
            {
                if (value > 2) throw new InvalidDataException($"Unknown response header: {value:X2}.");
                _type = value;
                continue;
            }

            switch (_type)
            {
                case 0:
                    messages.Add(new Acknowledgement(value));
                    break;
                case 1:
                    if (value is < 1 or > 3)
                        throw new InvalidDataException($"Invalid key number: {value}.");
                    messages.Add(new KeyPressed(value));
                    break;
                case 2 when _idHigh == -1:
                    _idHigh = value;
                    continue;
                case 2:
                    messages.Add(new DeviceId((ushort)((_idHigh << 8) | value)));
                    break;
            }
            Reset();
        }
        return messages;
    }

    public void Reset()
    {
        _type = -1;
        _idHigh = -1;
    }
}
