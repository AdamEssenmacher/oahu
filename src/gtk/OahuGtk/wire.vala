namespace OahuGtk {
    public errordomain WireError { INVALID }

    public abstract class Codec {
        private int depth;

        public void enter () throws WireError {
            if (++depth > 64)
                throw new WireError.INVALID ("too-deep");
        }

        public void leave () { depth--; }

        protected static void range (int64 value, int64 low, int64 high, string reason) throws WireError {
            if (value < low || value > high)
                throw new WireError.INVALID (reason);
        }

        public static uint64 bits (double value) {
            uint64 raw = 0;
            Memory.copy (&raw, &value, 8);
            return raw;
        }

        public static double from_bits (uint64 raw) {
            double value = 0;
            Memory.copy (&value, &raw, 8);
            return value;
        }
    }

    // One reader per message. Nothing is published until finish succeeds.
    public class Reader : Codec {
        private uint8[] data;
        private int at;

        public Reader (uint8[] message) { data = message; }

        public void finish () throws WireError {
            if (at != data.length)
                throw new WireError.INVALID ("leftover-bytes");
        }

        public uint64 varuint () throws WireError {
            uint64 result = 0;
            for (int i = 0; i < 10; i++) {
                if (at == data.length)
                    throw new WireError.INVALID ("varuint-truncated");
                uint8 b = data[at++];
                if (i == 9 && b > 1)
                    throw new WireError.INVALID (b >= 128 ? "varuint-too-long" : "varuint-overflow");
                result |= ((uint64) (b & 127)) << (i * 7);
                if (b < 128)
                    return result;
            }
            assert_not_reached ();
        }

        public int count () throws WireError {
            uint64 n = varuint ();
            if (n > int.MAX)
                throw new WireError.INVALID ("count-too-large");
            return (int) n;
        }

        public int items (bool batch = false) throws WireError {
            int n = count ();
            if (batch && n == 0)
                throw new WireError.INVALID ("batch-empty");
            if (n > data.length - at)
                throw new WireError.INVALID (batch ? "batch-count-exceeds-bytes" : "list-count-exceeds-bytes");
            return n;
        }

        public int index (int size, bool operation = false) throws WireError {
            uint64 n = varuint ();
            if (n >= size)
                throw new WireError.INVALID (operation ? "tag-range" : "index-range");
            return (int) n;
        }

        public bool flag (bool presence = false) throws WireError {
            if (at == data.length || data[at] > 1)
                throw new WireError.INVALID (presence ? "presence-invalid" :
                    (at == data.length ? "bool-or-double-truncated" : "bool-invalid"));
            return data[at++] == 1;
        }

        public int64 wide () throws WireError {
            uint64 n = varuint ();
            return (int64) (n >> 1) ^ -(int64) (n & 1);
        }

        public int integer () throws WireError {
            int64 n = wide ();
            range (n, int.MIN, int.MAX, "int-overflow");
            return (int) n;
        }

        public int64 instant () throws WireError {
            int64 n = wide ();
            range (n, -62135596800000LL, 253402300799999LL, "instant-range");
            return n;
        }

        public int day () throws WireError {
            int n = integer ();
            range (n, -719162, 2932896, "day-range");
            return n;
        }

        public int64 time () throws WireError {
            int64 n = wide ();
            range (n, 0, 863999999999LL, "time-range");
            return n;
        }

        public double real () throws WireError {
            if (data.length - at < 8)
                throw new WireError.INVALID ("bool-or-double-truncated");
            uint64 raw = 0;
            Memory.copy (&raw, &data[at], 8);
            at += 8;
            return from_bits (uint64.from_little_endian (raw));
        }

        // 0xRRGGBBAA, with straight alpha.
        public uint32 color () throws WireError {
            if (data.length - at < 4)
                throw new WireError.INVALID ("color-truncated");
            uint32 rgba = 0;
            Memory.copy (&rgba, &data[at], 4);
            at += 4;
            return uint32.from_big_endian (rgba);
        }

        public Bytes bytes () throws WireError {
            int n = count ();
            if (n > data.length - at)
                throw new WireError.INVALID ("bytes-length-exceeds-bytes");
            at += n;
            return new Bytes (data[at - n:at]);
        }

        public string text () throws WireError {
            int n = count ();
            if (n > data.length - at)
                throw new WireError.INVALID ("string-length-exceeds-bytes");
            var result = new StringBuilder ();
            int end = at + n;
            // GLib strings are NUL-terminated. Validate each run before copying it.
            while (at < end) {
                int start = at;
                while (at < end && data[at] != 0)
                    at++;
                if (at > start) {
                    unowned string part = (string) (&data[start]);
                    if (!part.validate (at - start))
                        throw new WireError.INVALID ("string-utf8");
                    result.append_len (part, at - start);
                }
                if (at < end) {
                    result.append_unichar (0xfffd);
                    at++;
                }
            }
            return result.str;
        }
    }

    public class Writer : Codec {
        private ByteArray buffer = new ByteArray ();
        public unowned uint8[] data { get { return buffer.data; } }

        public void varuint (uint64 n) {
            while (n >= 128) {
                buffer.append ({ (uint8) (n | 128) });
                n >>= 7;
            }
            buffer.append ({ (uint8) n });
        }

        public void count (int n) throws WireError {
            if (n < 0)
                throw new WireError.INVALID ("negative-count");
            varuint (n);
        }

        public void items (int n, bool batch = false) throws WireError {
            if (batch && n == 0)
                throw new WireError.INVALID ("empty-batch");
            count (n);
        }

        public void index (int n, int size) throws WireError {
            range (n, 0, size - 1, "index-range");
            varuint (n);
        }

        public void flag (bool value) { buffer.append ({ (uint8) (value ? 1 : 0) }); }
        public void wide (int64 n) { varuint (((uint64) n << 1) ^ (uint64) (n >> 63)); }
        public void integer (int n) { wide (n); }

        public void instant (int64 n) throws WireError {
            range (n, -62135596800000LL, 253402300799999LL, "instant-range");
            wide (n);
        }

        public void day (int n) throws WireError {
            range (n, -719162, 2932896, "day-range");
            integer (n);
        }

        public void time (int64 n) throws WireError {
            range (n, 0, 863999999999LL, "time-range");
            wide (n);
        }

        public void real (double value) {
            uint64 raw = bits (value).to_little_endian ();
            buffer.append (((uint8[]) (&raw))[0:8]);
        }

        public void color (uint32 value) {
            uint32 rgba = value.to_big_endian ();
            buffer.append (((uint8[]) (&rgba))[0:4]);
        }

        public void bytes (Bytes value) throws WireError {
            count ((int) value.length);
            buffer.append (value.get_data ());
        }

        public void text (string value) throws WireError {
            utf8 (value.data);
        }

        public void utf8 (uint8[] value, bool key = false) throws WireError {
            if (key && (0 in value || (value.length > 0 && !((string) value).validate (value.length))))
                throw new WireError.INVALID ("row-key");
            count (value.length);
            buffer.append (value);
        }
    }
}
