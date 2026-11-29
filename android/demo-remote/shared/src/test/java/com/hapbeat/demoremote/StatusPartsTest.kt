package com.hapbeat.demoremote

import com.hapbeat.demoremote.adb.DemoInputFile
import com.hapbeat.demoremote.adb.DemoInputSummary
import com.hapbeat.demoremote.adb.DeviceAddress
import com.hapbeat.demoremote.adb.DeviceAddressFile
import com.hapbeat.demoremote.adb.DeviceAddressRead
import com.hapbeat.demoremote.adb.DeviceAddressSummary
import com.hapbeat.demoremote.data.HubSettingsAccess
import com.hapbeat.demoremote.data.HubSettingsSnapshot
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class StatusPartsTest {
    private fun hub(delivery: String?) = HubSettingsSnapshot(
        revision = 1, hapticsUi = false, recenterUi = false, handStyle = "ghost", narrationVolume = 50, staffWaiting = false,
        player = -1, group = 1, demos = emptyList(), hapticsDelivery = delivery,
    )

    @Test
    fun marksBatteryAndOnOff() {
        assertEquals(StatusPart("○", StatusTone.GOOD), StatusParts.mark(true))
        assertEquals(StatusPart("×", StatusTone.WARN), StatusParts.mark(false))
        assertEquals(StatusPart("-", StatusTone.WARN), StatusParts.mark(null))
        assertEquals(StatusPart("--%", StatusTone.WARN), StatusParts.battery(null))
        assertEquals(StatusPart("20%", StatusTone.BAD), StatusParts.battery(20))
        assertEquals(StatusPart("85%", StatusTone.VALUE), StatusParts.battery(85))
        assertEquals(StatusTone.GOOD, StatusParts.onOff(true).tone)
        assertEquals(StatusTone.WARN, StatusParts.onOff(false).tone)
    }

    @Test
    fun deliveryFireAndStreamDiffer() {
        val fire = HubSettingsAccess.deliveryStatusParts("boxing", hub("fire"), null)
        val stream = HubSettingsAccess.deliveryStatusParts("boxing", hub("stream"), null)
        assertEquals(StatusPart("本体保存（FIRE）", StatusTone.GOOD), fire.last())
        assertEquals(StatusPart("ストリーム", StatusTone.VALUE), stream.last())
        assertNotEquals(fire.last().tone, stream.last().tone)
        // The words before the value stay plain; joined they are the old one-line text.
        assertEquals(StatusTone.PLAIN, fire.first().tone)
        assertEquals("触覚の送り方（Hub の設定）: 本体保存（FIRE）", fire.joinToString("") { it.text })
        assertEquals(StatusTone.WARN, HubSettingsAccess.deliveryStatusParts("boxing", null, null).last().tone)
        assertEquals(StatusTone.WARN, HubSettingsAccess.deliveryStatusParts("boxing", hub(null), null).last().tone)
        // MORPH: its own option, fire / stream / off.
        assertEquals(StatusTone.GOOD, HubSettingsAccess.deliveryStatusParts(DemoCatalog.MORPH_ID, hub("stream"), mapOf("haptics_mode" to "fire")).last().tone)
        assertEquals(StatusTone.VALUE, HubSettingsAccess.deliveryStatusParts(DemoCatalog.MORPH_ID, hub("fire"), emptyMap()).last().tone)
        assertEquals(StatusTone.WARN, HubSettingsAccess.deliveryStatusParts(DemoCatalog.MORPH_ID, hub("fire"), mapOf("haptics_mode" to "off")).last().tone)
    }

    @Test
    fun groupAndGesture() {
        val hubPackage = DemoCatalog.HUB_PACKAGE
        assertEquals(
            listOf(StatusPart("グループ ", StatusTone.PLAIN), StatusPart("2", StatusTone.VALUE)),
            DeviceAddressFile.groupStatusParts(DeviceAddressSummary(hubPackage, DeviceAddressRead.Value(DeviceAddress(1, 2)), false)),
        )
        assertEquals(StatusPart("指定なし", StatusTone.VALUE), DeviceAddressFile.groupStatusParts(DeviceAddressSummary(hubPackage, DeviceAddressRead.Missing, false)).last())
        assertEquals(StatusPart("混在", StatusTone.WARN), DeviceAddressFile.groupStatusParts(DeviceAddressSummary(hubPackage, DeviceAddressRead.Missing, true)).last())
        assertEquals(StatusPart("--", StatusTone.WARN), DeviceAddressFile.groupStatusParts(null).last())
        assertEquals(StatusPart("有効", StatusTone.GOOD), DemoInputFile.statePart(DemoInputSummary(true, false)))
        assertEquals(StatusPart("無効", StatusTone.VALUE), DemoInputFile.statePart(DemoInputSummary(false, false)))
        assertEquals(StatusPart("混在", StatusTone.WARN), DemoInputFile.statePart(DemoInputSummary(null, true)))
        assertEquals(StatusPart("未取得", StatusTone.WARN), DemoInputFile.statePart(null))
    }
}
