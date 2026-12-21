/*
 * log.c
 *
 *  Created on: 2026. 9. 21.
 *      Author: Yubin Kim
 *
 *  PRJ-RWH: SD 카드(FatFs) 저장을 뺀 RAM 버퍼 버전. 원본은 personal_project_fw.
 */

#include "log.h"
#include "info.h"
//-- Definition
//
#define LOG_LINE_MAX 128
#define LOG_BUF_MAX 1024

//-- Functions
//
static void cliLog(int argc, char *argv[]);

//-- Variables
//
static bool logShowEnable = false;
static char log_buf[LOG_BUF_MAX];
static uint32_t log_len = 0;
static uint32_t log_boot_no = 0;

void logInit(void)
{
  logShowEnable = false;
  log_len = 0;
  cliAdd("log", cliLog);
}

void logAdd(LogLevel_t level, const char *tag, const char *fmt, ...)
{
  static const char *level_ch[] = { "INFO", "WARN", "ERROR" };

  char line[LOG_LINE_MAX];
  uint32_t tick = HAL_GetTick();

  // Header : [B0017 T00012.345][INFO][SVC]
  if (level > LOG_ERROR)
    level = LOG_ERROR;

  int len = snprintf(line, sizeof(line), "[B%04lu T%05lu.%03lu][%-5s][%-4s] ",
      log_boot_no, tick / 1000, tick % 1000, level_ch[level], tag);

  if (len <= 0 || len >= (int) sizeof(line))
    return;

  va_list args;
  va_start(args, fmt);
  int body = vsnprintf(&line[len], sizeof(line) - len, fmt, args);
  va_end(args);
  if (body < 0)
    return;
  len += body;
  if (len >= (int) sizeof(line))
    len = sizeof(line) - 1;

  if (logShowEnable)
    cliPrintf("%s", line);

  // 버퍼가 차면 오래된 앞부분을 버리고 최근 로그만 유지
  uint32_t need = (uint32_t) len + 2;
  if (log_len + need > LOG_BUF_MAX)
  {
    uint32_t drop = log_len + need - LOG_BUF_MAX;
    char *nl = memchr(&log_buf[drop], '\n', log_len - drop);
    drop = (nl != NULL) ? (uint32_t) (nl - log_buf) + 1 : log_len;
    memmove(log_buf, &log_buf[drop], log_len - drop);
    log_len -= drop;
  }
  memcpy(&log_buf[log_len], line, len);
  log_len += len;
  log_buf[log_len++] = '\r';
  log_buf[log_len++] = '\n';
}

void logUpdate(void)
{
  // SD flush 제거. 나중에 저장 매체를 붙이면 여기서 내보낸다.
}

void logShow(uint32_t tail_bytes)
{
  uint32_t start = 0;
  if (tail_bytes > 0 && log_len > tail_bytes)
    start = log_len - tail_bytes;

  char line[LOG_LINE_MAX];
  uint32_t pos = 0;
  for (uint32_t i = start; i < log_len; i++)
  {
    if (log_buf[i] == '\n')
    {
      line[pos] = 0;
      cliPrintf("%s", line);
      pos = 0;
    }
    else if (log_buf[i] != '\r' && pos < sizeof(line) - 1)
    {
      line[pos++] = log_buf[i];
    }
  }
}

static void cliLog(int argc, char *argv[])
{
  bool ret = false;

  if (argc == 2)
  {
    if (cliCheck(argv[1], "write"))
    {
      logInfo("CLI", "test");
      ret = true;
    }
    else if (cliCheck(argv[1], "read"))
    {
      logShow(0);
      ret = true;
    }
    else if (cliCheck(argv[1], "clear"))
    {
      log_len = 0;
      cliPrintf("log clear ok");
      ret = true;
    }
  }
  else if (argc == 3 && cliCheck(argv[1], "show"))
  {
    if (cliCheck(argv[2], "enable"))
    {
      logShowEnable = true;
      cliPrintf("log show enable");
      ret = true;
    }
    else if (cliCheck(argv[2], "disable"))
    {
      logShowEnable = false;
      cliPrintf("log show disable");
      ret = true;
    }
  }

  if (ret == false)
  {
    cliPrintf("log write");
    cliPrintf("log read");
    cliPrintf("log clear");
    cliPrintf("log show [enable|disable]");
  }
}
