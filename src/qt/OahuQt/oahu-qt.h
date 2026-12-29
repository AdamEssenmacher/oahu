#pragma once

#include <stdint.h>

// The host copies the port into the model. Bytes are borrowed only until a callback returns.
// All calls run on the Qt thread. Destroy releases the model before the host releases context.
typedef struct OahuPort {
    void *context;
    void (*subscribe)(void *, int32_t);
    void (*unsubscribe)(void *, int32_t);
    void (*run)(void *, int32_t, const uint8_t *, int32_t);
    int32_t (*runAwaited)(void *, int32_t, int64_t, const uint8_t *, int32_t);
    void (*cancel)(void *, int64_t);
    void (*fault)(void *, const char *);
    void (*close)(void *);
} OahuPort;

typedef struct OahuProvider {
    uint32_t version;
    uint64_t hash;
    void *(*create)(void);
    int32_t (*open)(void *, const OahuPort *, int32_t mounted);
    void (*receive)(void *, int32_t, const uint8_t *, int32_t);
    void (*complete)(void *, int64_t);
    void (*destroy)(void *);
    int64_t (*registerMount)(void *);
    void (*unregisterMount)(int64_t);
} OahuProvider;

#ifdef __cplusplus
extern "C"
#endif
const OahuProvider *oahu_qt_provider(const char *contract);
