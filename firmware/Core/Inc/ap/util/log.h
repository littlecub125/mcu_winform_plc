/*
 * log.h
 *
 *  Created on: 2026. 9. 21.
 *      Author: Yubin Kim
 */


#ifndef INC_AP_UTIL_LOG_H_
#define INC_AP_UTIL_LOG_H_

#include "hw_def.h"
/* @formatter:off */

typedef enum
{
  LOG_INFO = 0,
  LOG_WARN,
  LOG_ERROR,
} LogLevel_t;

#define logInfo(tag, ...)   logAdd(LOG_INFO,  tag, __VA_ARGS__)
#define logWarn(tag, ...)   logAdd(LOG_WARN,  tag, __VA_ARGS__)
#define logErr(tag, ...)    logAdd(LOG_ERROR, tag, __VA_ARGS__)

void logInit(void);
void logUpdate(void);
void logShow(uint32_t tail_bytes);
void logAdd(LogLevel_t level, const char *tag, const char *fmt, ...);

/* @formatter:on */

#endif /* INC_AP_UTIL_LOG_H_ */
