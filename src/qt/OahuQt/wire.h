#pragma once
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>

namespace Oahu::Wire {

// Consume a whole integer state message. The wire format allows redundant zero
// groups up to ten bytes, even though a writer needs at most five for an int.
inline std::optional<int32_t> readInt(std::span<const uint8_t> bytes)
{
    uint64_t value = 0;
    if (bytes.size() > 10)
        return {};
    for (std::size_t at = 0; at < bytes.size(); ++at) {
        const auto part = bytes[at];
        if (at == 9 && part > 1)
            return {};
        value |= uint64_t(part & 127) << (7 * at);
        if (!(part & 128)) {
            if (value > UINT32_MAX || at + 1 != bytes.size())
                return {};
            return int32_t(value >> 1) ^ -int32_t(value & 1);
        }
    }
    return {};
}

}
