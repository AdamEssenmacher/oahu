package com.adamessenmacher.referenceapp

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import java.time.*
import java.time.format.DateTimeFormatter
import java.util.Locale

internal val LocalSchedule = staticCompositionLocalOf { false }

private enum class DisplayZone(val label: String, val zone: ZoneId) {
    NewYork("New York", ZoneId.of("America/New_York")),
    London("London", ZoneId.of("Europe/London")),
}

private val clock = DateTimeFormatter.ofPattern("HH:mm", Locale.ROOT)
private fun LocalDate.asDay() = CalendarDay(year, monthValue, dayOfMonth)

@Composable
internal fun TaskSchedule(model: TaskDetailViewModel) {
    var display by rememberSaveable { mutableStateOf(DisplayZone.NewYork) }
    val start = model.start.atZone(display.zone)
    val end = model.end.atZone(display.zone)
    val minutes = model.duration.toMinutes().toInt()

    Text("Display time zone", style = MaterialTheme.typography.titleSmall)
    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
        DisplayZone.entries.forEachIndexed { index, item ->
            SegmentedButton(
                selected = item == display, onClick = { display = item },
                shape = SegmentedButtonDefaults.itemShape(index, DisplayZone.entries.size),
            ) { Text(item.label) }
        }
    }
    Text("Appointment", style = MaterialTheme.typography.titleMedium)
    AppointmentRow("Start", start) { model.start = it }
    AppointmentRow("End", end, model::setEnd)
    MinuteStepper(minutes) { model.duration = Duration.ofMinutes(it.toLong()) }
    Text(
        "${start.format(clock)} → ${end.format(clock)} · $minutes min",
        style = MaterialTheme.typography.titleLarge, color = MaterialTheme.colorScheme.primary,
    )
    Text("The task lasts at least 15 minutes and at most eight hours.", style = MaterialTheme.typography.bodyMedium)
    HorizontalDivider()
    Text("Local calendar", style = MaterialTheme.typography.titleMedium)
    val due = model.dueDay
    Row(
        Modifier.fillMaxWidth().toggleable(due != null, role = Role.Switch) {
            model.dueDay = if (it) start.toLocalDate().asDay() else null
        },
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text("Due date", Modifier.weight(1f))
        Switch(checked = due != null, onCheckedChange = null)
    }
    if (due != null) {
        PickerRow("Due") {
            DayButton("Due date", LocalDate.of(due.year, due.month, due.day)) { model.dueDay = it.asDay() }
        }
    }
    PickerRow("Daily reminder") {
        val reminder = model.reminder
        TimeButton("Daily reminder", LocalTime.of(reminder.hour, reminder.minute)) {
            model.reminder = ClockTime(it.hour, it.minute)
        }
    }
    HorizontalDivider()
    Text("Example controls", style = MaterialTheme.typography.titleSmall)
    OutlinedButton(onClick = { model.setEnd(model.start) }) { Text("Set end to start") }
}

@Composable
private fun PickerRow(label: String, controls: @Composable () -> Unit) {
    FlowRow(
        Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End),
        itemVerticalAlignment = Alignment.CenterVertically,
    ) {
        Text(label, Modifier.weight(1f))
        controls()
    }
}

@Composable
private fun AppointmentRow(label: String, value: ZonedDateTime, propose: (Instant) -> Unit) {
    PickerRow(label) {
        // Keep the other component and the current offset when that offset is still valid.
        DayButton("$label date", value.toLocalDate()) { propose(value.with(it).toInstant()) }
        TimeButton("$label time", value.toLocalTime()) { propose(value.with(it).toInstant()) }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DayButton(label: String, value: LocalDate, select: (LocalDate) -> Unit) {
    var open by remember { mutableStateOf(false) }
    FilledTonalButton(onClick = { open = true }, modifier = Modifier.semantics { contentDescription = label }) {
        Text(value.toString())
    }
    if (!open) return
    val picker = rememberDatePickerState(initialSelectedDate = value, yearRange = 1900..2101)
    val day = picker.getSelectedDate()
    DatePickerDialog(
        onDismissRequest = { open = false },
        confirmButton = {
            TextButton(enabled = day != null, onClick = {
                if (day != null) select(day)
                open = false
            }) { Text("OK") }
        },
        dismissButton = { TextButton(onClick = { open = false }) { Text("Cancel") } },
    ) { DatePicker(picker) }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun TimeButton(label: String, value: LocalTime, select: (LocalTime) -> Unit) {
    var open by remember { mutableStateOf(false) }
    FilledTonalButton(onClick = { open = true }, modifier = Modifier.semantics { contentDescription = label }) {
        Text(value.format(clock))
    }
    if (!open) return
    val picker = rememberTimePickerState(value.hour, value.minute, is24Hour = true)
    var typing by rememberSaveable { mutableStateOf(false) }
    TimePickerDialog(
        onDismissRequest = { open = false },
        title = { Text(label) },
        confirmButton = {
            TextButton(onClick = {
                select(LocalTime.of(picker.hour, picker.minute))
                open = false
            }) { Text("OK") }
        },
        dismissButton = { TextButton(onClick = { open = false }) { Text("Cancel") } },
        modeToggleButton = {
            TextButton(onClick = { typing = !typing }) { Text(if (typing) "Clock" else "Keyboard") }
        },
    ) {
        if (typing) TimeInput(picker) else TimePicker(picker)
    }
}
