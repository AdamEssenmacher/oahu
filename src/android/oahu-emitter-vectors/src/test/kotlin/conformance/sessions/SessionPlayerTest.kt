@file:OptIn(OahuGeneratedApi::class)

package conformance.sessions

import com.adamessenmacher.oahu.abi.OahuPort
import com.adamessenmacher.oahu.abi.OahuSink
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuWriter
import conformance.values.VectorPort
import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import kotlinx.coroutines.CoroutineExceptionHandler
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.Parameterized
import java.io.File
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.util.concurrent.Executor

/**
 * Plays each recorded session of tests/conformance/sessions, read in place, through the model the Kotlin emitter
 * generated from the sessions contract, on a port that stands in for the exporter, as that folder's README says. The
 * set of sessions is the folder's .json files: the run fails if it has none.
 */
@RunWith(Parameterized::class)
class SessionPlayerTest(private val name: String) {
    private val session = Session.read(File(folder, name))

    @Test
    fun the_hash_is_that_of_the_generated_model_s_signature() {
        // The generated code carries no hash. Each generated file's header holds its lines of the signature it was
        // generated from: the model's file the contract's, streams' and members' lines in order, and each type's file
        // that type's line. The signature does not say the types' order, so their lines are compared as a set.
        val generated = File(property("oahu.sessions.generated"))
        val files = checkNotNull(generated.listFiles { file -> file.name.endsWith(".kt") }) {
            "The folder $generated of the sessions contract's generated Kotlin is missing. Write it by running " +
                "KotlinConformanceSourcesTests in tests/build/AdamE.Oahu.Build.Tests with OAHU_WRITE_KOTLIN_VECTORS=1."
        }
        val headers = files.associate { file ->
            file.name to file.readLines().drop(1).takeWhile { it.startsWith("// ") }.map { it.removePrefix("// ") }
        }
        val (types, model) = session.signature.partition { it.startsWith("type ") }
        assertEquals("the model's signature lines", model, headers.getValue("SessionViewModel.kt"))
        assertEquals("the types' signature lines", types.toSet(), (headers - "SessionViewModel.kt").values.flatten().toSet())
        assertEquals("the types' files", types.size, headers.size - 1)
        val digest = MessageDigest.getInstance("SHA-256").digest(session.signature.joinToString("\n").toByteArray(Charsets.UTF_8))
        assertEquals(session.hash, digest.take(8).joinToString("") { "%02x".format(it) })
    }

    @Test
    fun the_model_plays_the_session() {
        Player(session).play()
    }

    companion object {
        // Read when used, so that a missing property fails with its own message, not in the class's initializer.
        private val folder get() = File(property("oahu.sessions"))

        // The test task of :oahu-emitter-vectors sets both properties; a runner that skips it does not.
        private fun property(name: String) = checkNotNull(System.getProperty(name)) {
            "The system property $name is not set. The Gradle task :oahu-emitter-vectors:test sets it, so run the tests through it."
        }

        @JvmStatic
        @Parameterized.Parameters(name = "{0}")
        fun files(): List<String> {
            val files = checkNotNull(folder.listFiles { file -> file.isFile && file.name.endsWith(".json") }) { "The sessions folder $folder is missing." }
            val names = files.map { it.name }.sorted()
            check(names.isNotEmpty()) { "The folder $folder holds no session files." }
            return names
        }
    }
}

/** A session file, as the README gives its format. */
private class Session(val signature: List<String>, val hash: String, val streams: Map<Int, String>, val steps: List<Step>) {
    companion object {
        fun read(file: File): Session {
            val root = JsonParser.parseString(file.readText()).asJsonObject
            // Exactly the number 1: Gson's asInt would read 1.5, or the string "1", as 1.
            val format = root["format"]
            check(format != null && format.isJsonPrimitive && format.asJsonPrimitive.isNumber && format.asString == "1") {
                "${file.name}: format $format is not 1, the one version this player knows."
            }
            check(root["contract"].asString == "SessionViewModel") { "${file.name}: contract ${root["contract"]}." }
            val streams = root["streams"].asJsonArray.associate { it.asJsonObject["number"].asInt to it.asJsonObject["kind"].asString }
            val steps = root["steps"].asJsonArray.mapIndexed { index, element ->
                Step(element.asJsonObject).also { check(it.index == index) { "${file.name}: step $index is numbered ${it.index}." } }
            }
            return Session(root["signature"].asJsonArray.map { it.asString }, root["hash"].asString, streams, steps)
        }
    }
}

private class Step(
    val json: JsonObject,
    // A probe's own bytes for a message, in place of the file's.
    val bytes: ByteArray = hex(json["hex"]?.asString ?: "") { "Step ${json["step"]}: hex $it" },
) {
    val index = json["step"].asInt
    val direction: String = json["direction"].asString
    val action: String = json["action"].asString
    val inside: Int? = json["inside"]?.takeUnless { it.isJsonNull }?.asInt
    val stream get() = json["stream"].asInt
    val member get() = json["member"].asInt
    val value: JsonElement? get() = json["value"]
    val refused: Int? get() = json["refused"]?.asJsonObject?.get("operation")?.asInt
    val rows: List<Entry>? get() = json["rows"]?.asJsonArray?.map { entry(it.asJsonObject) }

    init {
        val known = mapOf("to-csharp" to setOf("subscribe", "unsubscribe", "call", "close"), "to-native" to setOf("message"), "native" to setOf("collect"), "view-model" to setOf("change"))
        check(action in known[direction].orEmpty()) { "Step $index has a kind no player knows: $direction $action." }
    }

    // A probe of this step with its own bytes, the list's rows after them, and the operation they are refused at.
    fun withBytes(bytes: ByteArray, rows: List<Entry>, refused: Int?): Step {
        val copy = json.deepCopy()
        copy.remove("refused")
        copy.add("rows", JsonArray().apply { rows.forEach { add(entryJson(it)) } })
        if (refused != null) copy.add("refused", JsonObject().apply { addProperty("operation", refused) })
        return Step(copy, bytes)
    }
}

/**
 * Stands in for the exporter. Everything runs on the test thread, which is the connection's UI thread:
 * - The player drives each top-level step (inside nothing): it opens the model at the first subscribe, delivers a
 *   message, makes a call, starts a collector or closes the model. A top-level step of any other kind fails the run.
 * - The port answers each port call the model makes by the step it expects next, and runs the steps inside it before it
 *   returns: a subscribe's or a call's messages, and a delivery's calls, which it makes the model run while the delivery
 *   is the running step.
 * - A message's value is checked as soon as the model has applied it, before any step inside it runs. During the opening
 *   the model is not built yet, so each stream's last value there is checked once the opening ends.
 * - Collectors run on a queue the player drains after each delivery returns and after each top-level step, so a
 *   collector takes each event before the next is delivered, as one the runtime resumes inline does, and its 64-slot
 *   buffer never fills during a call that sends many. A collector here only records what it receives and makes no port
 *   call, so draining it inside a call cannot change the order of the port calls.
 * - Each collector keeps its own list of what it received. The first collector of a stream must receive every message
 *   of the stream since the subscribe, which holds while at most 64 of them come before its collect step, the newest 64
 *   the runtime keeps for it; a session past that fails. A later collector of the stream must receive only the
 *   messages sent after its collect step.
 * - A failure anywhere ends the run: one in a step or a port call is thrown through the model's call back to the player,
 *   a collector's is kept and thrown once the queue is drained, and a fault the model reports fails the run after its
 *   top-level step unless the step is a refused batch.
 */
private class Player(private val session: Session, private val probing: Boolean = false) : OahuPort {
    private val steps = session.steps
    private var next = 0
    private val running = ArrayDeque<Step>()
    private var sink: OahuSink? = null
    private var model: SessionViewModel? = null
    // The checks of the opening's messages, the last of each stream, which run once the model is built.
    private val openingChecks = linkedMapOf<Int, () -> Unit>()
    private val faults = mutableListOf<String>()
    private var faultsAllowed = 0
    private val queue = ArrayDeque<Runnable>()
    private var collectorFailure: Throwable? = null
    // A collector's failure is kept for play() to throw; one collector's failure does not cancel the others.
    private val scope = CoroutineScope(
        SupervisorJob() + Executor { queue.addLast(it) }.asCoroutineDispatcher() +
            CoroutineExceptionHandler { _, failure -> collectorFailure?.addSuppressed(failure) ?: run { collectorFailure = failure } },
    )
    private class Collector(val step: Step, val first: Boolean) {
        val received = mutableListOf<String>()
    }
    private val collectors = mutableListOf<Collector>()

    fun play() {
        try {
            while (next < steps.size) {
                val step = steps[next]
                when (step.action) {
                    // A generated model subscribes every stream as it opens, in the order of their numbers.
                    "subscribe" -> {
                        check(model == null) { "Step ${step.index} subscribes after the model opened." }
                        model = SessionViewModel(this)
                    }
                    "message" -> deliver(expect("message"))
                    "call" -> {
                        run(step)
                        check(next > step.index) { "The model did not run the call of step ${step.index}." }
                    }
                    "close" -> within(expect("close")) { model().`_close`() }
                    "collect" -> collect(expect("collect"))
                    "change" -> expect("change")
                    else -> error("Step ${step.index} is a ${step.direction} ${step.action} inside nothing, which the player does not drive.")
                }
                check(running.isEmpty())
                if (model != null) {
                    for (check in openingChecks.values) check()
                    openingChecks.clear()
                }
                runCollectors()
                collectorFailure?.let { throw it }
                check(faults.size <= faultsAllowed) { "The model reported a fault at step ${step.index}: ${faults.last()}" }
            }
            for (collector in collectors) {
                val step = collector.step
                val sent = steps.filter { it.action == "message" && it.stream == step.stream && (collector.first || it.index > step.index) }
                    .map { hex(it.bytes) }
                val which = if (collector.first) "first" else "later"
                assertEquals("the events the $which collector of stream ${step.stream} from step ${step.index} received", sent, collector.received)
            }
        } finally {
            scope.cancel()
        }
    }

    private fun runCollectors() {
        while (queue.isNotEmpty()) queue.removeFirst().run()
    }

    private fun model() = checkNotNull(model) { "Step ${steps[next].index}: the model has not opened." }

    // The next step, which must be of this kind, of this stream or member if one is given, and inside the step running
    // now.
    private fun expect(action: String, stream: Int? = null, member: Int? = null): Step {
        val asked = action + (stream?.let { " of stream $it" } ?: "") + (member?.let { " of member $it" } ?: "")
        val step = checkNotNull(steps.getOrNull(next)) { "The model made a port call ($asked) after the session ended." }
        val matches = step.action == action && (stream == null || step.stream == stream) && (member == null || step.member == member)
        check(matches) { "Step ${step.index} is ${described(step)}, but the model made a port call: $asked." }
        check(step.inside == running.lastOrNull()?.index) {
            "Step ${step.index} is inside ${step.inside}, but arrived inside ${running.lastOrNull()?.index}."
        }
        next++
        return step
    }

    // A step's action and the stream or member it names.
    private fun described(step: Step) = step.action + when {
        step.json.has("stream") -> " of stream ${step.stream}"
        step.json.has("member") -> " of member ${step.member}"
        else -> ""
    }

    // Runs [action] as [step], then each step inside it that the port does not answer, and checks none is left.
    private fun within(step: Step, action: () -> Unit = {}) {
        running.addLast(step)
        try {
            action()
            while (steps.getOrNull(next)?.inside == step.index) {
                val inner = steps[next]
                when (inner.action) {
                    "message" -> deliver(expect("message"))
                    // A call inside a delivery: the port makes the model run it before the delivery returns.
                    "call" -> {
                        check(step.action == "message") { "Step ${inner.index} is a call inside step ${step.index}, which is not a delivery." }
                        run(inner)
                        check(next > inner.index) { "The model did not run the call of step ${inner.index} within the delivery of step ${step.index}." }
                    }
                    else -> error("Step ${inner.index} is a ${inner.action} inside step ${step.index}, which the model did not make.")
                }
            }
        } finally {
            running.removeLast()
        }
    }

    private fun deliver(step: Step) {
        val faultsBefore = faults.size
        val refused = step.refused
        if (refused != null) faultsAllowed++
        val check: (() -> Unit)? = when (val kind = session.streams[step.stream]) {
            "state" -> { { assertEquals("step ${step.index}", hex(step.bytes), hex(encode { ReadingCodec.write(it, model().level) })) } }
            "editable" -> { { assertEquals("step ${step.index}", hex(step.bytes), hex(encode { it.writeString(model().title) })) } }
            "list" -> {
                checkNotNull(step.rows) { "Step ${step.index}, a keyed list's message, has no rows." }
                    .let { rows -> { assertEquals("rows after step ${step.index}", rows, model().entries) } }
            }
            "events" -> null
            else -> error("Step ${step.index} names stream ${step.stream}, of kind $kind.")
        }
        within(step) {
            checkNotNull(sink).receive(step.stream, ByteBuffer.wrap(step.bytes))
            // The model applied the message before receive returned, as nothing else was being applied.
            if (check != null) if (model == null) openingChecks[step.stream] = check else check()
        }
        runCollectors()
        if (refused != null) {
            assertEquals("faults reported for the refused batch of step ${step.index}", faultsBefore + 1, faults.size)
            if (!probing) refusedAt(step, refused)
        }
    }

    // The batch is refused at the operation the file names: in a model that played the session to here, the
    // operations before it apply with no fault and leave the rows they make, and those up to it fault and leave the
    // rows the file gives, those before the batch.
    private fun refusedAt(step: Step, operation: Int) {
        val operations = step.value!!.asJsonArray.map { it.asJsonObject }
        assertEquals("the batch of step ${step.index}, written again", hex(step.bytes), hex(batch(operations)))
        val before = steps.take(step.index)
        val rows = checkNotNull(before.lastOrNull { it.action == "message" && it.stream == step.stream }?.rows) {
            "Step ${step.index} refuses a batch on stream ${step.stream}, which has no rows before it."
        }
        if (operation > 0) {
            val prefix = operations.take(operation)
            Player(Session(session.signature, session.hash, session.streams, before + step.withBytes(batch(prefix), applied(rows, prefix), null)), probing = true).play()
        }
        Player(Session(session.signature, session.hash, session.streams, before + step.withBytes(batch(operations.take(operation + 1)), step.rows!!, operation)), probing = true).play()
    }

    private fun run(step: Step) {
        val model = model()
        val value = step.value
        when (step.member) {
            0 -> model.title = value!!.asString
            1 -> model.reset()
            2 -> model.choose(value?.takeUnless { it.isJsonNull }?.let { Shade.valueOf(it.asString) })
            3 -> model.load(value!!.asJsonObject.let { Query(it["Text"].asString, it["Limit"].asInt) })
            4 -> model.fail()
            else -> error("Step ${step.index} calls member ${step.member}, which the contract does not have.")
        }
    }

    private fun collect(step: Step) {
        check(step.stream == 2 || step.stream == 3) { "Step ${step.index} collects stream ${step.stream}, which is not an events stream." }
        val first = collectors.none { it.step.stream == step.stream }
        if (first) {
            val before = steps.count { it.action == "message" && it.stream == step.stream && it.index < step.index }
            check(before <= 64) {
                "Step ${step.index} first collects stream ${step.stream} after $before of its messages, more than the newest 64 the runtime keeps for a first collector."
            }
        }
        val received = Collector(step, first).also { collectors.add(it) }.received
        val model = model()
        scope.launch {
            when (step.stream) {
                2 -> model.notices.collect { notice -> received.add(hex(encode { NoticeCodec.write(it, notice) })) }
                else -> model.pings.collect { received.add("") }
            }
        }
    }

    override fun connect(sink: OahuSink) {
        this.sink = sink
    }

    override fun subscribe(stream: Int) = within(expect("subscribe", stream = stream))

    override fun unsubscribe(stream: Int) {
        expect("unsubscribe", stream = stream)
    }

    override fun run(member: Int, argument: ByteBuffer) {
        val bytes = ByteArray(argument.remaining()).also { argument.get(it) }
        val step = expect("call", member = member)
        assertArrayEquals("the bytes of the call of step ${step.index}", step.bytes, bytes)
        within(step)
    }

    // A session records calls of the form that returns at once, which the player makes; nothing it plays awaits one.
    override fun runAwaited(member: Int, call: Long, argument: ByteBuffer): Boolean =
        error("The model awaited member $member, which no recorded session does.")

    override fun cancel(call: Long) = error("The model cancelled awaited call $call, which no recorded session makes.")

    override fun reportFault(message: String) {
        faults.add(message)
    }
}

// A keyed-list batch, as the wire format writes one: its count, then each operation's index of kind and its fields.
private fun batch(operations: List<JsonObject>): ByteArray = encode { writer ->
    writer.writeIndex(operations.size, Int.MAX_VALUE)
    for (operation in operations) {
        val (kind, fields) = operation.entrySet().single()
        val field = fields.asJsonObject
        when (kind) {
            "insert" -> { writer.writeIndex(0, 5); writer.writeIndex(field["index"].asInt, Int.MAX_VALUE); EntryCodec.write(writer, entry(field["item"].asJsonObject)) }
            "remove" -> { writer.writeIndex(1, 5); writer.writeIndex(field["index"].asInt, Int.MAX_VALUE) }
            "move" -> { writer.writeIndex(2, 5); writer.writeIndex(field["from"].asInt, Int.MAX_VALUE); writer.writeIndex(field["to"].asInt, Int.MAX_VALUE) }
            "replace" -> { writer.writeIndex(3, 5); writer.writeIndex(field["index"].asInt, Int.MAX_VALUE); EntryCodec.write(writer, entry(field["item"].asJsonObject)) }
            "clear" -> writer.writeIndex(4, 5)
            else -> error("A batch has an operation no player knows: $kind.")
        }
    }
}

// The rows [operations] leave when applied to [rows] in order, as the contracts' list operations say.
private fun applied(rows: List<Entry>, operations: List<JsonObject>): List<Entry> {
    val list = rows.toMutableList()
    for (operation in operations) {
        val (kind, fields) = operation.entrySet().single()
        val field = fields.asJsonObject
        when (kind) {
            "insert" -> list.add(field["index"].asInt, entry(field["item"].asJsonObject))
            "remove" -> list.removeAt(field["index"].asInt)
            "move" -> list.add(field["to"].asInt, list.removeAt(field["from"].asInt))
            "replace" -> list[field["index"].asInt] = entry(field["item"].asJsonObject)
            "clear" -> list.clear()
            else -> error("A batch has an operation no player knows: $kind.")
        }
    }
    return list
}

private fun entry(json: JsonObject) = Entry(json["Key"].asString, json["Text"].asString, json["Rank"].asInt)

private fun entryJson(entry: Entry) = JsonObject().apply {
    addProperty("Key", entry.key)
    addProperty("Text", entry.text)
    addProperty("Rank", entry.rank)
}

// Bytes as the README writes them: lowercase hex digits, two to a byte. [where] names the text in an error.
private fun hex(text: String, where: (String) -> String): ByteArray {
    check(text.matches(Regex("([0-9a-f]{2})*"))) { "${where("\"$text\"")} is not an even number of lowercase hex digits." }
    return ByteArray(text.length / 2) { text.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
}

private fun hex(bytes: ByteArray): String = bytes.joinToString("") { "%02x".format(it) }

// The bytes [write] writes, through a connection's call, as the other conformance tests write values.
private fun encode(write: (OahuWriter) -> Unit): ByteArray = VectorPort.write(write).getOrThrow()
