package com.hapbeat.demoremote.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import com.hapbeat.demoremote.RemoteViewModel
import com.hapbeat.demoremote.data.HubDemo
import com.hapbeat.demoremote.data.QrImport
import com.hapbeat.demoremote.data.TransferResult

/**
 * Confirmation of a QR / link import: the playlist (name, demos with options), 本数 (3 / 4 / すべて) and 開始 for each
 * preset. 開始 puts the import into the phone's QR import slot and starts it at once; 取り込むだけ only puts it there.
 * Hub presets 1..3 are never written. A refused payload shows only the reason.
 */
@Composable
fun PresetImportDialog(vm: RemoteViewModel) {
    when (val pending = vm.pendingImport) {
        null -> Unit
        is TransferResult.Rejected -> AlertDialog(
            onDismissRequest = vm::dismissImport,
            title = { Text("取り込めません") },
            text = { Text(pending.message, color = StatusRed) },
            confirmButton = { TextButton(onClick = vm::dismissImport) { Text("閉じる") } },
        )
        is TransferResult.Accepted -> AlertDialog(
            // Only the buttons close it: a tap outside (e.g. while unlocking the phone) must not drop the import.
            onDismissRequest = {},
            properties = DialogProperties(dismissOnBackPress = false, dismissOnClickOutside = false),
            title = { Text("QR の取り込み") },
            text = {
                Column(Modifier.heightIn(max = 480.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(
                        "${vm.selectedQuest?.label ?: "-"} で始めます。QR の取り込み枠に入れ（前の取り込みと入れ替わります）、Hub のプリセット 1〜3 は変えません",
                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                    QrImportContent(vm, pending, vm.selectedHubDemos) { vm.acceptImport(it) }
                }
            },
            confirmButton = { TextButton(onClick = { vm.acceptImport() }) { Text("取り込むだけ") } },
            dismissButton = { TextButton(onClick = vm::dismissImport) { Text("やめる") } },
        )
    }
}

/**
 * The content of an import (the dialog and the 起動 tab's QR import slot): 本数, per-demo options taken out, and each
 * preset with its demos (the ones past 本数 dimmed as not played this time) and 開始 ([onStart] with its index).
 */
@Composable
internal fun QrImportContent(vm: RemoteViewModel, import: TransferResult.Accepted, hubDemos: List<HubDemo>?, onStart: (Int) -> Unit) {
    Text("本数（先頭から。混み具合で選ぶ）", style = MaterialTheme.typography.bodySmall)
    // Same width for the three; the chosen one filled, never bold (the width would change).
    ButtonGrid(QrImport.PLAY_COUNTS, columns = QrImport.PLAY_COUNTS.size) { count, modifier ->
        ActionButton(
            QrImport.playCountText(count), enabled = true, modifier = modifier, outlined = vm.qrPlayCount != count, compact = true,
        ) { vm.selectQrPlayCount(count) }
    }
    // Per-demo (device) options a playlist never holds were taken out.
    if (import.droppedDeviceOptions.isNotEmpty()) {
        Text(
            "${import.droppedDeviceOptions.joinToString("、")}は Quest ごとの設定のため外しました（デモタブで設定）",
            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
    val block = vm.qrStartBlockReason
    import.presets.forEachIndexed { i, preset ->
        val played = QrImport.playedCount(preset.steps, vm.qrPlayCount)
        Column(Modifier.fillMaxWidth().background(MaterialTheme.colorScheme.surfaceVariant).padding(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(preset.name, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Bold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    Text("${played} 本で開始（全 ${preset.steps.size} 本）", style = MaterialTheme.typography.bodySmall)
                }
                ActionButton("開始", enabled = block == null) { onStart(i) }
            }
            preset.steps.forEachIndexed { n, step ->
                val skipped = n >= played
                Text(
                    "${n + 1}. ${stepSummary(step, hubDemos)}" + if (skipped) "（今回は遊ばない）" else "",
                    style = MaterialTheme.typography.bodySmall,
                    color = if (skipped) MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.5f) else MaterialTheme.colorScheme.onSurface,
                )
            }
        }
    }
    // Fixed line: why 開始 is off.
    Text(block ?: " ", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
}
