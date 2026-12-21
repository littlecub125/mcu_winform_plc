/*
 * dxl.h
 *
 *  Created on: Oct 24, 2026
 *      Author: Yubin Kim
 */

#ifndef INC_HW_PROTOCOL_DXL_H_
#define INC_HW_PROTOCOL_DXL_H_

#include "hw_def.h"

bool dxlInit(UartPortName_t ch, uint8_t id);
bool dxlFeedByte(uint8_t data);
bool dxlReadReg(uint16_t addr, const uint8_t *p_buf, uint8_t len);
bool dxlWriteReg(uint16_t addr, const uint8_t *p_data, uint16_t len);

#endif /* INC_HW_PROTOCOL_DXL_H_ */
