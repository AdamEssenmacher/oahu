namespace OahuGtk {
    // One complete zigzag integer. The format permits redundant zero groups up to
    // ten bytes, but no trailing bytes, overflow or unterminated continuation.
    public bool read_int (uint8[] message, out int value) {
        value = 0;
        if (message.length > 10)
            return false;
        uint64 raw = 0;
        for (int i = 0; i < message.length; i++) {
            uint8 part = message[i];
            if (i == 9 && part > 1)
                return false;
            raw |= ((uint64) (part & 127)) << (7 * i);
            if ((part & 128) == 0) {
                if (raw > uint32.MAX || i + 1 != message.length)
                    return false;
                value = (int) (raw >> 1) ^ -(int) (raw & 1);
                return true;
            }
        }
        return false;
    }
}
