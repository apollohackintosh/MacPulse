// MacPulse – low-level sensor access (Apple Silicon)
// Temperatures come from two places: the IOHID sensor hub and the SMC.
// Fans come from the SMC. Everything here works without admin rights.

#ifndef MACPULSE_SENSORS_H
#define MACPULSE_SENSORS_H

#include <stdint.h>

typedef struct {
    char name[64];
    double value;
} PulseSensor;

typedef struct {
    double actual;
    double minimum;
    double maximum;
} PulseFan;

/// Reads every IOHID temperature sensor. Returns how many were written to `out`.
int32_t pulse_hid_temps(PulseSensor *out, int32_t max);

/// Opens the SMC and finds its temperature and fan keys. Call once.
/// Returns the number of temperature keys found, or -1 if the SMC can't be opened.
int32_t pulse_smc_init(void);

/// Reads the SMC temperature keys found by pulse_smc_init.
int32_t pulse_smc_read_temps(PulseSensor *out, int32_t max);

/// Reads the SMC fan speeds (rpm). Returns the number of fans.
int32_t pulse_smc_read_fans(PulseFan *out, int32_t max);

#endif
