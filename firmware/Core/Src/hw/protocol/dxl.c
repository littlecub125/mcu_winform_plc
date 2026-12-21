/*
 * dxl.c
 *
 *  Created on: Oct 24, 2026
 *      Author: Yubin Kim
 */
#include "hw_def.h"   // 원본엔 include가 없어 빌드 안 됨 (작성 중 파일). hw/protocol은 include 경로 밖이라 hw_def.h만

//-- Definition
//
typedef enum
{
  DXL_STATE_HEADER_1,   // 0xFF
  DXL_STATE_HEADER_2,   // 0xFF
  DXL_STATE_HEADER_3,   // 0xFD
  DXL_STATE_HEADER_4,   // 0x00
  DXL_STATE_ID,
  DXL_STATE_LENGTH_L,
  DXL_STATE_LENGTH_H,
  DXL_STATE_PARAM,      // Instruction + Parameter
  DXL_STATE_CRC_L,
  DXL_STATE_CRC_H
} DxlState_t;


//-- Functions
//
static uint16_t dxlCrc16(uint16_t crc, const uint8_t *p_data, uint16_t len);

static void dxlHandlePacket(void);
static void dxlSendStatus(uint8_t err, const uint8_t *p_param, uint16_t len);

static void dxlInstPing(void);
static void dxlInstRead(const uint8_t *p_param, uint16_t len);
static void dxlInstWrite(const uint8_t *p_param, uint16_t len);

//-- Variables 
//


bool dxlInit(UartPortName_t ch, uint8_t id)
{
  return true;
}

bool dxlFeedByte(uint8_t data)
{
  return true;
}

bool dxlReadReg(uint16_t addr, const uint8_t *p_buf, uint8_t len)
{
  return true;
}

bool dxlWriteReg(uint16_t addr, const uint8_t *p_data, uint16_t len)
{
  return true;
}
