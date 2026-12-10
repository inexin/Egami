using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Egami.Formats;

/// <summary>
/// The MQ adaptive binary arithmetic encoder of JBIG2 (ITU-T T.88 Annex E.2), written from T.88's description of INITENC, ENCODE,
/// CODEMPS, CODELPS, RENORME, BYTEOUT and FLUSH. Contexts are the same one-byte states <see cref="MqDecoder"/> keeps (Qe index
/// times two plus the MPS sense), so a model's context array means the same to both and starts all zero.
/// </summary>
internal sealed class MqEncoder
{
    private readonly MemoryStream _output;
    private uint _a;
    private uint _c;
    private int _ct;

    // The byte BP points at, not yet written: T.88's B. A carry out of C may still add one to it.
    private int _b;

    // Whether B holds a byte; at the start BP is before the data, where the carry can never reach.
    private bool _hasB;

    /// <summary>Starts encoding into <paramref name="output"/> (INITENC).</summary>
    internal MqEncoder(MemoryStream output)
    {
        _output = output;
        _a = 0x8000;
        _c = 0;
        _ct = 12;
    }

    /// <summary>Encodes decision <paramref name="d"/> in the context whose state is <paramref name="state"/>, updating the state (ENCODE).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Encode(int d, ref byte state)
    {
        uint s = state;
        uint entry = Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(MqDecoder.StateTable), (nint)s);
        uint qe = entry & 0xFFFF;
        _a -= qe;
        if (d == (int)(s & 1))
        {
            // CODEMPS.
            if ((_a & 0x8000) != 0)
            {
                _c += qe;
                return;
            }

            if (_a < qe)
            {
                _a = qe;
            }
            else
            {
                _c += qe;
            }

            state = (byte)(entry >> 16);
        }
        else
        {
            // CODELPS.
            if (_a < qe)
            {
                _c += qe;
            }
            else
            {
                _a = qe;
            }

            state = (byte)(entry >> 24);
        }

        Renormalize();
    }

    /// <summary>
    /// Encodes <paramref name="count"/> MPS decisions in a context that stays in the state it is in, as a run of white pixels whose
    /// context does not change does: while A stays at least 0x8000 no renormalization happens, so the run costs one subtraction.
    /// </summary>
    internal void EncodeMpsRun(int count, ref byte state)
    {
        while (count > 0)
        {
            uint qe = MqDecoder.StateTable[state] & 0xFFFF;
            int free = (int)((_a - 0x8000) / qe);
            if (free >= count)
            {
                _a -= (uint)count * qe;
                _c += (uint)count * qe;
                return;
            }

            if (free > 0)
            {
                _a -= (uint)free * qe;
                _c += (uint)free * qe;
                count -= free;
            }

            Encode(state & 1, ref state);
            count--;
        }
    }

    /// <summary>Ends the data (FLUSH): the last bits of C, then the 0xFF 0xAC marker T.88 E.2.9 ends it with.</summary>
    internal void Flush()
    {
        // SETBITS.
        uint temp = _c + _a;
        _c |= 0xFFFF;
        if (_c >= temp)
        {
            _c -= 0x8000;
        }

        _c <<= _ct;
        ByteOut();
        _c <<= _ct;
        ByteOut();
        if (_hasB)
        {
            _output.WriteByte((byte)_b);
            if (_b != 0xFF)
            {
                _output.WriteByte(0xFF);
            }
        }
        else
        {
            _output.WriteByte(0xFF);
        }

        _output.WriteByte(0xAC);
        _hasB = false;
    }

    private void Renormalize()
    {
        do
        {
            _a <<= 1;
            _c <<= 1;
            _ct--;
            if (_ct == 0)
            {
                ByteOut();
            }
        }
        while ((_a & 0x8000) == 0);
    }

    private void ByteOut()
    {
        if (_hasB && _b == 0xFF)
        {
            Next((int)(_c >> 20));
            _c &= 0xFFFFF;
            _ct = 7;
        }
        else if (_c < 0x8000000)
        {
            Next((int)(_c >> 19));
            _c &= 0x7FFFF;
            _ct = 8;
        }
        else
        {
            // The carry goes into B.
            _b++;
            if (_b == 0xFF)
            {
                _c &= 0x7FFFFFF;
                Next((int)(_c >> 20));
                _c &= 0xFFFFF;
                _ct = 7;
            }
            else
            {
                Next((int)(_c >> 19));
                _c &= 0x7FFFF;
                _ct = 8;
            }
        }
    }

    /// <summary>Moves BP on: writes B and makes <paramref name="value"/> the new B.</summary>
    private void Next(int value)
    {
        if (_hasB)
        {
            _output.WriteByte((byte)_b);
        }

        _b = value;
        _hasB = true;
    }
}
