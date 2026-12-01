// MacPulse – low-level sensor access (Apple Silicon)

#include "Sensors.h"

#include <CoreFoundation/CoreFoundation.h>
#include <IOKit/IOKitLib.h>
#include <mach/mach.h>
#include <stdio.h>
#include <string.h>

// ---------------------------------------------------------------------------
// IOHID temperature sensors (private but stable IOKit API, used by many
// monitoring tools). Declared with void* so no IOKit HID header is needed.
// ---------------------------------------------------------------------------

extern void *IOHIDEventSystemClientCreate(CFAllocatorRef allocator);
extern int IOHIDEventSystemClientSetMatching(void *client, CFDictionaryRef match);
extern CFArrayRef IOHIDEventSystemClientCopyServices(void *client);
extern CFTypeRef IOHIDServiceClientCopyProperty(void *service, CFStringRef key);
extern void *IOHIDServiceClientCopyEvent(void *service, int64_t type, int32_t options, int64_t timestamp);
extern double IOHIDEventGetFloatValue(void *event, int32_t field);

#define PULSE_HID_EVENT_TEMPERATURE 15

static void *gHIDClient = NULL;

int32_t pulse_hid_temps(PulseSensor *out, int32_t max) {
    if (out == NULL || max <= 0) return 0;

    if (gHIDClient == NULL) {
        gHIDClient = IOHIDEventSystemClientCreate(kCFAllocatorDefault);
        if (gHIDClient == NULL) return 0;

        int page = 0xff00;   // Apple vendor page
        int usage = 5;       // temperature sensor
        CFNumberRef pageNum = CFNumberCreate(kCFAllocatorDefault, kCFNumberIntType, &page);
        CFNumberRef usageNum = CFNumberCreate(kCFAllocatorDefault, kCFNumberIntType, &usage);
        const void *keys[] = { CFSTR("PrimaryUsagePage"), CFSTR("PrimaryUsage") };
        const void *values[] = { pageNum, usageNum };
        CFDictionaryRef match = CFDictionaryCreate(kCFAllocatorDefault, keys, values, 2,
                                                   &kCFTypeDictionaryKeyCallBacks,
                                                   &kCFTypeDictionaryValueCallBacks);
        IOHIDEventSystemClientSetMatching(gHIDClient, match);
        CFRelease(match);
        CFRelease(pageNum);
        CFRelease(usageNum);
    }

    CFArrayRef services = IOHIDEventSystemClientCopyServices(gHIDClient);
    if (services == NULL) return 0;

    int32_t n = 0;
    CFIndex count = CFArrayGetCount(services);
    for (CFIndex i = 0; i < count && n < max; i++) {
        void *service = (void *)CFArrayGetValueAtIndex(services, i);
        if (service == NULL) continue;

        CFTypeRef name = IOHIDServiceClientCopyProperty(service, CFSTR("Product"));
        void *event = IOHIDServiceClientCopyEvent(service, PULSE_HID_EVENT_TEMPERATURE, 0, 0);

        if (name != NULL && event != NULL && CFGetTypeID(name) == CFStringGetTypeID()) {
            double value = IOHIDEventGetFloatValue(event, PULSE_HID_EVENT_TEMPERATURE << 16);
            if (value > 0.0 && value < 150.0) {
                memset(out[n].name, 0, sizeof(out[n].name));
                CFStringGetCString((CFStringRef)name, out[n].name, sizeof(out[n].name), kCFStringEncodingUTF8);
                out[n].value = value;
                n++;
            }
        }
        if (event != NULL) CFRelease(event);
        if (name != NULL) CFRelease(name);
    }
    CFRelease(services);
    return n;
}

// ---------------------------------------------------------------------------
// SMC (System Management Controller)
// ---------------------------------------------------------------------------

#define SMC_KERNEL_INDEX   2
#define SMC_CMD_READ_BYTES 5
#define SMC_CMD_READ_INDEX 8
#define SMC_CMD_READ_INFO  9

typedef struct {
    char major;
    char minor;
    char build;
    char reserved[1];
    uint16_t release;
} SMCVersion;

typedef struct {
    uint16_t version;
    uint16_t length;
    uint32_t cpuPLimit;
    uint32_t gpuPLimit;
    uint32_t memPLimit;
} SMCPLimitData;

typedef struct {
    uint32_t dataSize;
    uint32_t dataType;
    char dataAttributes;
} SMCKeyInfo;

typedef struct {
    uint32_t key;
    SMCVersion vers;
    SMCPLimitData pLimitData;
    SMCKeyInfo keyInfo;
    char result;
    char status;
    char data8;
    uint32_t data32;
    unsigned char bytes[32];
} SMCParam;

typedef struct {
    uint32_t key;
    uint32_t size;
    uint32_t type;
    char name[5];
} SMCKeyRecord;

#define MAX_TEMP_KEYS 1024
#define MAX_FANS 8

static io_connect_t gSMC = 0;
static SMCKeyRecord gTempKeys[MAX_TEMP_KEYS];
static int32_t gTempCount = 0;
static int32_t gFanCount = 0;

static uint32_t fourcc(const char *s) {
    return ((uint32_t)(unsigned char)s[0] << 24) | ((uint32_t)(unsigned char)s[1] << 16) |
           ((uint32_t)(unsigned char)s[2] << 8) | (uint32_t)(unsigned char)s[3];
}

static void fourcc_string(uint32_t key, char *out) {
    out[0] = (char)(key >> 24);
    out[1] = (char)(key >> 16);
    out[2] = (char)(key >> 8);
    out[3] = (char)key;
    out[4] = 0;
}

static int smc_call(SMCParam *in, SMCParam *out) {
    size_t outSize = sizeof(SMCParam);
    kern_return_t kr = IOConnectCallStructMethod(gSMC, SMC_KERNEL_INDEX, in, sizeof(SMCParam), out, &outSize);
    return kr == KERN_SUCCESS && out->result == 0;
}

static int smc_key_info(uint32_t key, uint32_t *size, uint32_t *type) {
    SMCParam in, out;
    memset(&in, 0, sizeof(in));
    memset(&out, 0, sizeof(out));
    in.key = key;
    in.data8 = SMC_CMD_READ_INFO;
    if (!smc_call(&in, &out)) return 0;
    *size = out.keyInfo.dataSize;
    *type = out.keyInfo.dataType;
    return 1;
}

static int smc_read(uint32_t key, uint32_t size, unsigned char *bytes) {
    SMCParam in, out;
    memset(&in, 0, sizeof(in));
    memset(&out, 0, sizeof(out));
    in.key = key;
    in.keyInfo.dataSize = size;
    in.data8 = SMC_CMD_READ_BYTES;
    if (!smc_call(&in, &out)) return 0;
    memcpy(bytes, out.bytes, size > 32 ? 32 : size);
    return 1;
}

static int smc_key_at(uint32_t index, uint32_t *key) {
    SMCParam in, out;
    memset(&in, 0, sizeof(in));
    memset(&out, 0, sizeof(out));
    in.data8 = SMC_CMD_READ_INDEX;
    in.data32 = index;
    if (!smc_call(&in, &out)) return 0;
    *key = out.key;
    return 1;
}

static double smc_decode(uint32_t type, uint32_t size, const unsigned char *b) {
    if (type == fourcc("flt ") && size == 4) {
        float f;
        memcpy(&f, b, 4);
        return (double)f;
    }
    if (type == fourcc("sp78") && size == 2) return (double)(int16_t)((b[0] << 8) | b[1]) / 256.0;
    if (type == fourcc("fpe2") && size == 2) return (double)((b[0] << 8) | b[1]) / 4.0;
    if (type == fourcc("ui8 ") && size >= 1) return (double)b[0];
    if (type == fourcc("ui16") && size >= 2) return (double)((b[0] << 8) | b[1]);
    if (type == fourcc("ui32") && size >= 4)
        return (double)(((uint32_t)b[0] << 24) | ((uint32_t)b[1] << 16) | ((uint32_t)b[2] << 8) | (uint32_t)b[3]);
    return -1.0;
}

static double smc_value(const char *name) {
    uint32_t key = fourcc(name), size = 0, type = 0;
    unsigned char bytes[32];
    if (!smc_key_info(key, &size, &type)) return -1.0;
    if (!smc_read(key, size, bytes)) return -1.0;
    return smc_decode(type, size, bytes);
}

int32_t pulse_smc_init(void) {
    if (gSMC != 0) return gTempCount;

    io_service_t service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("AppleSMC"));
    if (service == 0) return -1;
    kern_return_t kr = IOServiceOpen(service, mach_task_self(), 0, &gSMC);
    IOObjectRelease(service);
    if (kr != KERN_SUCCESS) {
        gSMC = 0;
        return -1;
    }

    double keyCount = smc_value("#KEY");
    uint32_t total = keyCount > 0 ? (uint32_t)keyCount : 0;

    for (uint32_t i = 0; i < total && gTempCount < MAX_TEMP_KEYS; i++) {
        uint32_t key = 0, size = 0, type = 0;
        unsigned char bytes[32];
        if (!smc_key_at(i, &key)) continue;
        if ((char)(key >> 24) != 'T') continue;
        if (!smc_key_info(key, &size, &type)) continue;
        if (type != fourcc("flt ") && type != fourcc("sp78")) continue;
        if (!smc_read(key, size, bytes)) continue;
        double v = smc_decode(type, size, bytes);
        if (v <= 0.0 || v > 150.0) continue;   // skip unused / bogus sensors

        SMCKeyRecord *rec = &gTempKeys[gTempCount++];
        rec->key = key;
        rec->size = size;
        rec->type = type;
        fourcc_string(key, rec->name);
    }

    double fans = smc_value("FNum");
    gFanCount = fans > 0 ? (int32_t)fans : 0;
    if (gFanCount > MAX_FANS) gFanCount = MAX_FANS;

    return gTempCount;
}

int32_t pulse_smc_read_temps(PulseSensor *out, int32_t max) {
    if (gSMC == 0 || out == NULL) return 0;
    int32_t n = 0;
    for (int32_t i = 0; i < gTempCount && n < max; i++) {
        unsigned char bytes[32];
        SMCKeyRecord *rec = &gTempKeys[i];
        if (!smc_read(rec->key, rec->size, bytes)) continue;
        double v = smc_decode(rec->type, rec->size, bytes);
        if (v <= 0.0 || v > 150.0) continue;
        memset(out[n].name, 0, sizeof(out[n].name));
        memcpy(out[n].name, rec->name, 5);
        out[n].value = v;
        n++;
    }
    return n;
}

int32_t pulse_smc_read_fans(PulseFan *out, int32_t max) {
    if (gSMC == 0 || out == NULL) return 0;
    int32_t n = 0;
    for (int32_t i = 0; i < gFanCount && n < max; i++) {
        char key[5];
        snprintf(key, sizeof(key), "F%dAc", (int)i);
        double actual = smc_value(key);
        snprintf(key, sizeof(key), "F%dMn", (int)i);
        double minimum = smc_value(key);
        snprintf(key, sizeof(key), "F%dMx", (int)i);
        double maximum = smc_value(key);
        if (actual < 0) continue;
        out[n].actual = actual;
        out[n].minimum = minimum;
        out[n].maximum = maximum;
        n++;
    }
    return n;
}
