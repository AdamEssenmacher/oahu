package com.adamessenmacher.oahu.runtime

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertSame
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class OahuKeyedListTest {
    private data class Row(val key: String, val title: String = key)

    private val port = TestPort()
    private val connection = OahuConnection(port)

    private fun writeRow(writer: OahuWriter, row: Row) = writer.nested {
        writer.writeString(row.key)
        writer.writeString(row.title)
    }

    private fun readRow(reader: OahuReader) = reader.nested {
        Row(reader.readString(), reader.readString())
    }

    private fun send(vararg operations: ListOp<Row>) {
        port.send(4) { it.writeBatch(operations.asList(), Row::key, ::writeRow) }
    }

    private fun subscribe(
        vararg rows: Row,
        keyOf: (Row) -> String = Row::key,
        onBatch: (List<ListOp<Row>>, List<Row>) -> Unit = { _, _ -> },
    ): StateFlow<List<Row>> {
        port.replay = {
            val inserts = rows.mapIndexed { index, row -> ListOp.Insert(index, row) }
            send(ListOp.Clear, *inserts.toTypedArray())
        }
        return connection.subscribeKeyedList(4, keyOf, ::readRow, onBatch)
    }

    @Test
    fun aBadSecondOperationReportsOnceInsideDeliveryAndPublishesNothing() = runBlocking {
        val batches = mutableListOf<List<ListOp<Row>>>()
        val rows = subscribe(Row("a")) { operations, _ -> batches.add(operations) }
        val original = rows.value
        val observed = mutableListOf<List<Row>>()
        val collector = launch(Dispatchers.Unconfined) { rows.collect { observed.add(it) } }
        var delivering = false
        var synchronous = false
        port.onFault = {
            synchronous = delivering && connection.isClosed && rows.value === original
            // A returning test port must not be able to restart delivery while reporting.
            send(ListOp.Clear)
        }
        try {
            delivering = true
            send(ListOp.Insert(1, Row("b")), ListOp.Remove(2))
            delivering = false
            send(ListOp.Remove(0))
            assertTrue(synchronous)
            assertSame(original, rows.value)
            assertEquals(listOf(original), observed)
            assertEquals(listOf(listOf(ListOp.Clear, ListOp.Insert(0, Row("a")))), batches)
            val diagnostic = port.faults.single()
            assertTrue(diagnostic, diagnostic.contains("Stream 4"))
            assertTrue(diagnostic, diagnostic.contains("position 1"))
            assertTrue(diagnostic, diagnostic.contains("list size 2"))
            assertTrue(diagnostic, diagnostic.contains("Remove index 2"))
        } finally {
            collector.cancelAndJoin()
        }
    }

    @Test
    fun eachAcceptedBatchArrivesWithItsPublishedSnapshotEvenWhenTheRowsAreEqual() {
        val a = Row("a")
        val b = Row("b")
        val replay = listOf(ListOp.Clear, ListOp.Insert(0, a))
        val reinsert = listOf(ListOp.Remove(0), ListOp.Insert(0, a))
        val append = ListOp.Insert(1, b)
        val batches = mutableListOf<Pair<List<ListOp<Row>>, List<Row>>>()
        val currentRows = mutableListOf<List<Row>>()
        var rows: StateFlow<List<Row>>? = null

        rows = subscribe(a) { operations, snapshot ->
            batches.add(operations to snapshot)
            rows?.let { currentRows.add(it.value) }
        }
        assertEquals(listOf(replay to listOf(a)), batches)

        send(*reinsert.toTypedArray())
        send(append)
        assertEquals(listOf(replay to listOf(a), reinsert to listOf(a), listOf(append) to listOf(a, b)), batches)
        assertEquals(listOf(listOf(a), listOf(a, b)), currentRows)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aCollectorCanTriggerNestedBatchesWithoutReorderingModelUpdates() = runBlocking {
        val a = Row("a")
        val b = Row("b")
        val c = Row("c")
        val d = Row("d")
        val batches = mutableListOf<Pair<List<ListOp<Row>>, List<Row>>>()
        val rows = subscribe(a) { operations, snapshot -> batches.add(operations to snapshot) }
        port.onRun = { _, _ ->
            send(ListOp.Insert(2, c))
            send(ListOp.Insert(3, d))
        }
        val collector = launch(Dispatchers.Unconfined) {
            rows.collect { if (it == listOf(a, b)) connection.call(7) }
        }
        try {
            send(ListOp.Insert(1, b))
            assertEquals(
                listOf(
                    listOf(ListOp.Clear, ListOp.Insert(0, a)) to listOf(a),
                    listOf(ListOp.Insert(1, b)) to listOf(a, b),
                    listOf(ListOp.Insert(2, c)) to listOf(a, b, c),
                    listOf(ListOp.Insert(3, d)) to listOf(a, b, c, d),
                ),
                batches,
            )
            assertEquals(listOf(a, b, c, d), rows.value)
            assertTrue(port.faults.isEmpty())
        } finally {
            collector.cancelAndJoin()
        }
    }

    @Test
    fun replacingTheSubscriptionDuringSnapshotPublicationDetachesItsBatchCallback() = runBlocking {
        val a = Row("a")
        val b = Row("b")
        val original = mutableListOf<List<ListOp<Row>>>()
        val replacement = mutableListOf<List<ListOp<Row>>>()
        val rows = subscribe(a) { operations, _ -> original.add(operations) }
        val collector = launch(Dispatchers.Unconfined) {
            rows.collect { snapshot ->
                if (snapshot.size == 2) {
                    connection.unsubscribe(4)
                    port.replay = { send(ListOp.Clear) }
                    connection.subscribeKeyedList(4, Row::key, ::readRow) { operations, _ ->
                        replacement.add(operations)
                    }
                }
            }
        }
        try {
            send(ListOp.Insert(1, b))
            send(ListOp.Insert(0, b))
            assertEquals(listOf(listOf(ListOp.Clear, ListOp.Insert(0, a))), original)
            assertEquals(listOf(listOf(ListOp.Clear), listOf(ListOp.Insert(0, b))), replacement)
            assertTrue(port.faults.isEmpty())
        } finally {
            collector.cancelAndJoin()
        }
    }

    @Test
    fun publishesOnlyTheFinalSnapshotAndKeepsEarlierSnapshotsImmutable() = runBlocking {
        val rows = subscribe(Row("a"), Row("b"), Row("c"))
        val first = rows.value
        val observed = mutableListOf<List<Row>>()
        val collector = launch(Dispatchers.Unconfined) { rows.collect { observed.add(it) } }
        try {
            send(
                ListOp.Move(0, 2),
                ListOp.Replace(1, Row("c", "Updated")),
                ListOp.Remove(0),
                ListOp.Insert(2, Row("b", "Reused")),
            )
            val second = listOf(Row("c", "Updated"), Row("a"), Row("b", "Reused"))
            assertEquals(second, rows.value)
            send(ListOp.Clear, ListOp.Insert(0, Row("a")))
            assertEquals(listOf(Row("a"), Row("b"), Row("c")), first)
            assertEquals(listOf(first, second, listOf(Row("a"))), observed)
            assertTrue(port.faults.isEmpty())
        } finally {
            collector.cancelAndJoin()
        }
    }

    @Test
    fun duplicateKeysAreRejectedEvenIfRemovedLaterAndTheirTextIsPrivate() {
        val rows = subscribe()
        send(ListOp.Insert(0, Row("private")), ListOp.Insert(1, Row("private")), ListOp.Remove(0))
        assertTrue(rows.value.isEmpty())
        val diagnostic = port.faults.single()
        assertTrue(diagnostic.contains("repeats an existing key"))
        assertFalse(diagnostic.contains("private"))
    }

    @Test
    fun distinctOrdinalKeysSurviveAcrossBatches() {
        val distinct = listOf("", "e\u0301", "é", "É", "🍍", "\uFFFD").map { Row(it) }
        val rows = subscribe(*distinct.toTypedArray())
        assertEquals(distinct, rows.value)
        send(ListOp.Move(5, 0), ListOp.Move(2, 2))
        assertEquals(listOf(distinct.last()) + distinct.dropLast(1), rows.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun prependsKeepTheirOrderAndAFailingRunReportsItsLogicalSize() {
        val rows = subscribe(Row("x"), Row("y"))
        val original = rows.value
        send(ListOp.Insert(0, Row("a")), ListOp.Insert(1, Row("b")), ListOp.Move(3, 2))
        val accepted = rows.value
        assertEquals(listOf(Row("a"), Row("b"), Row("y"), Row("x")), accepted)
        assertEquals(listOf(Row("x"), Row("y")), original)

        send(ListOp.Insert(0, Row("c")), ListOp.Insert(1, Row("d")), ListOp.Insert(2, Row("x")))
        assertSame(accepted, rows.value)
        val diagnostic = port.faults.single()
        assertTrue(diagnostic, diagnostic.contains("position 2"))
        assertTrue(diagnostic, diagnostic.contains("list size 6"))
        assertTrue(diagnostic, diagnostic.contains("repeats an existing key"))
    }

    @Test
    fun aBatchEndingInAPrependRunPublishesTheStagedRows() {
        val delivered = mutableListOf<List<Row>>()
        val rows = subscribe(Row("x"), Row("y")) { _, snapshot -> delivered.add(snapshot) }
        send(ListOp.Insert(0, Row("a")), ListOp.Insert(1, Row("b")))
        val expected = listOf(Row("a"), Row("b"), Row("x"), Row("y"))
        assertEquals(expected, rows.value)
        assertSame(rows.value, delivered.last())
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun interleavedInsertsKeepRetainedRowsAndValidateTheNextOperationAgainstTheMergedList() {
        val rows = subscribe(Row("a"), Row("b"), Row("c"), Row("d"))
        val original = rows.value
        send(
            ListOp.Insert(0, Row("x")), ListOp.Insert(2, Row("y")), ListOp.Insert(5, Row("z")),
            ListOp.Insert(7, Row("tail")), ListOp.Replace(4, Row("c", "updated")),
        )
        val accepted = rows.value
        assertEquals(listOf(Row("x"), Row("a"), Row("y"), Row("b"), Row("c", "updated"),
            Row("z"), Row("d"), Row("tail")), accepted)
        assertEquals(listOf(Row("a"), Row("b"), Row("c"), Row("d")), original)
        send(ListOp.Insert(1, Row("new")), ListOp.Insert(3, Row("other")), ListOp.Insert(6, Row("new")))
        assertSame(accepted, rows.value)
        val diagnostic = port.faults.single()
        assertTrue(diagnostic, diagnostic.contains("position 2"))
        assertTrue(diagnostic, diagnostic.contains("list size 10"))
    }

    @Test
    fun successiveInsertRunsKeepThePrefixAndSuffixAroundTheirGaps() {
        val rows = subscribe(Row("a"), Row("b"), Row("c"), Row("d"), Row("e"))
        send(
            ListOp.Insert(1, Row("x")), ListOp.Insert(2, Row("y")),
            ListOp.Insert(1, Row("p")), ListOp.Insert(4, Row("q")),
        )
        assertEquals(listOf("a", "p", "x", "y", "q", "b", "c", "d", "e"), rows.value.map { it.key })
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun sparsePairsAfterAnInterleavedRunUseTheUpdatedIndices() {
        val original = List(128) { Row("retained$it") }
        val rows = subscribe(*original.toTypedArray())
        val interleaved = original.flatMapIndexed { index, row -> listOf(Row("new$index"), row) }
        val operations = original.indices.map { ListOp.Insert(2 * it, Row("new$it")) }
        send(
            *operations.toTypedArray(),
            ListOp.Insert(0, Row("first")), ListOp.Insert(interleaved.size, Row("nearEnd")),
            ListOp.Insert(0, Row("second")), ListOp.Insert(interleaved.size + 2, Row("alsoNearEnd")),
        )
        val expected = listOf(Row("second"), Row("first")) + interleaved.dropLast(1) +
            listOf(Row("nearEnd"), Row("alsoNearEnd"), original.last())
        assertEquals(expected, rows.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun adjacentInsertGroupsKeepTheirOrderWhenTheNextRunRestartsAtZero() {
        val rows = subscribe(Row("a"), Row("b"), Row("c"), Row("d"))
        send(
            ListOp.Insert(0, Row("x")), ListOp.Insert(1, Row("y")),
            ListOp.Insert(5, Row("m")), ListOp.Insert(6, Row("n")),
            ListOp.Insert(0, Row("p")), ListOp.Insert(1, Row("q")), ListOp.Insert(9, Row("t")),
            ListOp.Replace(9, Row("t", "updated")),
        )
        assertEquals(
            listOf(Row("p"), Row("q"), Row("x"), Row("y"), Row("a"), Row("b"), Row("c"),
                Row("m"), Row("n"), Row("t", "updated"), Row("d")),
            rows.value,
        )
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun sparseRunsOfMultiRowGroupsMergeTheSameOnEitherSideOfTheShiftBudget() {
        val retained = List(96) { Row("retained$it") }
        // Densities from a lone group to a group before most rows cross the bulk-shift budget.
        for (seed in 0 until 240) {
            val random = kotlin.random.Random(seed)
            val density = 0.01 + (seed % 24) / 24.0
            val expected = ArrayList<Row>()
            for (slot in 0..retained.size) {
                if (random.nextDouble() < density) {
                    repeat(1 + random.nextInt(4)) { expected.add(Row("new$slot-$it")) }
                }
                if (slot < retained.size) expected.add(retained[slot])
            }
            val operations = expected.withIndex()
                .filter { it.value.key.startsWith("new") }
                .map { ListOp.Insert(it.index, it.value) }
            if (operations.isEmpty()) continue

            val host = TestPort()
            val link = OahuConnection(host)
            host.replay = { stream ->
                val replay = retained.mapIndexed { index, row -> ListOp.Insert(index, row) }
                host.send(stream) { it.writeBatch(listOf(ListOp.Clear) + replay, Row::key, ::writeRow) }
            }
            val rows = link.subscribeKeyedList(7, Row::key) { readRow(it) }
            host.send(7) { it.writeBatch(operations, Row::key, ::writeRow) }
            assertEquals("seed $seed", expected, rows.value)
            assertTrue(host.faults.isEmpty())
        }
    }

    @Test
    fun anInsertOutsideTheRunStartsANewRun() {
        val rows = subscribe(Row("x"), Row("y"))
        send(ListOp.Insert(0, Row("a")), ListOp.Insert(0, Row("b")))
        assertEquals(listOf(Row("b"), Row("a"), Row("x"), Row("y")), rows.value)
        assertTrue(port.faults.isEmpty())
    }

    @Test
    fun aRunRejectsAKeyItStagedEarlier() {
        val rows = subscribe(Row("x"), Row("y"))
        val original = rows.value
        send(ListOp.Insert(0, Row("a")), ListOp.Insert(1, Row("a")))
        assertSame(original, rows.value)
        val diagnostic = port.faults.single()
        assertTrue(diagnostic, diagnostic.contains("position 1"))
        assertTrue(diagnostic, diagnostic.contains("list size 3"))
        assertTrue(diagnostic, diagnostic.contains("repeats an existing key"))
    }

    @Test
    fun replacingOneRowReadsOnlyTheOldAndNewKeysAtAnyListSize() {
        for (size in listOf(64, 8192)) {
            val initial = List(size) { Row("row$it") }
            val keyReads = mutableListOf<Row>()
            val rows = subscribe(*initial.toTypedArray(), keyOf = { row ->
                keyReads.add(row)
                row.key
            })
            val original = rows.value
            keyReads.clear()
            val update = Row("row1", "updated")
            send(ListOp.Replace(1, update))
            assertEquals(2, keyReads.size)
            assertEquals(setOf(update, initial[1]), keyReads.toSet())
            assertEquals(initial, original)
            assertEquals(initial.toMutableList().apply { set(1, update) }, rows.value)
            connection.unsubscribe(4)
        }
    }

    @Test
    fun aReplacementCannotChangeIdentity() {
        val rows = subscribe(Row("a"))
        val original = rows.value
        send(ListOp.Replace(0, Row("b")))
        assertSame(original, rows.value)
        assertTrue(port.faults.single().contains("Replace changes"))
    }

    @Test
    fun everyOperationChecksItsIndicesAgainstTheCurrentSize() {
        val invalid = listOf(
            ListOp.Insert(2, Row("b")), ListOp.Remove(1), ListOp.Move(1, 0),
            ListOp.Move(0, 1), ListOp.Replace(1, Row("a")),
        )
        for (op in invalid) {
            val host = TestPort()
            val link = OahuConnection(host)
            host.replay = { s ->
                host.send(s) { it.writeBatch(listOf(ListOp.Clear, ListOp.Insert(0, Row("a"))), Row::key, ::writeRow) }
            }
            val rows = link.subscribeKeyedList(7, Row::key) { readRow(it) }
            host.send(7) { it.writeBatch(listOf(op), Row::key, ::writeRow) }
            assertEquals(listOf(Row("a")), rows.value)
            assertTrue(host.faults.single().contains("list size 1"))
        }
    }

    @Test
    fun wireErrorsTakePrecedenceOverAnImpossibleOperation() {
        val rows = subscribe()
        port.send(4) {
            it.writeBatch(listOf(ListOp.Remove(0)), Row::key, ::writeRow)
            it.writeBool(false)
        }
        assertTrue(rows.value.isEmpty())
        assertTrue(port.faults.single().contains("leftover-bytes"))
    }

    @Test
    fun aWellFormedStringContainingNulIsStillAnInvalidKey() {
        val rows = subscribe()
        port.send(4) {
            it.writeCount(1)
            it.writeVarUInt(0uL)
            it.writeCount(0)
            writeRow(it, Row("a\u0000b"))
        }
        assertTrue(rows.value.isEmpty())
        assertTrue(port.faults.single().contains("invalid row key"))
    }

    @Test
    fun aMissingReplayIsAFaultAndCallsThePortNoMore() {
        connection.subscribe(0, { Unit }) {}
        val failure = assertThrows(IllegalStateException::class.java) {
            connection.subscribeKeyedList(4, Row::key, ::readRow)
        }
        val report = "Stream 4 received no current value during subscribe."
        assertEquals(listOf(report), port.faults)
        assertEquals(report, failure.message)
        assertTrue(connection.isClosed)
        send(ListOp.Clear)
        connection.close()
        assertTrue(port.ended.isEmpty())
        assertEquals(listOf(report), port.faults)
    }

    @Test
    fun replayMustStartWithClearAndAppendEachRowInOrder() {
        port.replay = { send(ListOp.Insert(0, Row("a"))) }
        assertThrows(IllegalStateException::class.java) { connection.subscribeKeyedList(4, Row::key, ::readRow) }
        assertTrue(port.faults.single().contains("start with Clear"))

        val host = TestPort()
        val link = OahuConnection(host)
        host.replay = { s ->
            host.send(s) {
                it.writeBatch(listOf(ListOp.Clear, ListOp.Insert(0, Row("a")), ListOp.Clear), Row::key, ::writeRow)
            }
        }
        assertThrows(IllegalStateException::class.java) { link.subscribeKeyedList(4, Row::key, ::readRow) }
        assertTrue(host.faults.single().contains("position 2"))
    }
}
