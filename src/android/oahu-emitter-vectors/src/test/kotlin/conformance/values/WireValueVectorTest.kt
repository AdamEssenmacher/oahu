@file:OptIn(OahuGeneratedApi::class)

package conformance.values

import com.adamessenmacher.oahu.runtime.OahuBytes
import com.adamessenmacher.oahu.runtime.OahuColor
import com.adamessenmacher.oahu.runtime.OahuGeneratedApi
import com.adamessenmacher.oahu.runtime.OahuReader
import com.adamessenmacher.oahu.runtime.OahuWriter
import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonNull
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.google.gson.JsonPrimitive
import java.math.BigInteger
import java.time.Duration
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.junit.runners.Parameterized

/**
 * Every vector of the wire format's vector file whose type uses a record, union or enum, read and written through the
 * codecs the Kotlin emitter generated for them. A value is built from the vector's JSON with the generated
 * constructors, and a value read is walked back into JSON through the generated fields, by the names generated code
 * gives them; so two fields of one type in the wrong order, or a field under the wrong name, fail. Batches are the
 * keyed list's, and their vectors run with the generated model.
 */
@RunWith(Parameterized::class)
class WireValueVectorTest(private val name: String, private val vector: JsonObject) {
    companion object {
        @JvmStatic
        @Parameterized.Parameters(name = "{0}")
        fun cases(): List<Array<Any>> = Values.file["vectors"].asJsonArray
            .map { it.asJsonObject }
            .filter { !it["type"].asString.startsWith("batch<") && Values.declared(it["type"].asString).isNotEmpty() }
            .filter { Values.declaredAwaitingBytes(it["type"].asString).isEmpty() }
            .map { arrayOf(it["name"].asString, it) }
            .also { check(it.size >= 100) { "Only ${it.size} vectors use a declared type." } }
    }

    @Test
    fun matchesWireFormat() {
        val type = vector["type"].asString
        fun read() = VectorPort.read(vector["hex"].asString.hexToByteArray(), Values.reader(type))
        fun write() = VectorPort.write { Values.writer(type)(it, Values.build(type, vector["value"])) }

        when (val kind = vector["kind"].asString) {
            "round-trip", "decode-only", "encode-only" -> {
                val expected = if (kind == "encode-only") vector["reads"] else vector["value"]
                val read = read()
                assertTrue("$name: $read", read is VectorPort.Read.Value)
                assertEquals(name, Values.normal(type, expected), Values.json(type, (read as VectorPort.Read.Value).value))
                if (kind == "decode-only" && !vector.has("writes")) return
                val bytes = if (kind == "decode-only") vector["writes"] else vector["hex"]
                assertArrayEquals(name, bytes.asString.hexToByteArray(), write().getOrThrow())
            }
            "reject" -> assertEquals(name, VectorPort.Read.Rejected(vector["reason"].asString), read())
            "refuse" -> {
                val refused = write().exceptionOrNull()
                assertTrue("$name: $refused", refused is IllegalArgumentException)
                assertEquals(name, vector["reason"].asString, refused!!.message)
            }
            else -> error("Unknown vector kind $kind")
        }
    }
}

/** Values of the vector file's types, as the generated code declares them, and their codecs. */
internal object Values {
    private const val PACKAGE = "conformance.values"

    val file: JsonObject = checkNotNull(Values::class.java.getResourceAsStream("/vectors.json"))
        .bufferedReader().use { JsonParser.parseReader(it).asJsonObject }

    private val allTypes: Map<String, JsonObject> =
        file["types"].asJsonArray.map { it.asJsonObject }.associateBy { it["name"].asString }

    /**
     * The declared types that hold a bytes value, directly or through another declared type. A contract cannot hold
     * bytes yet, so the emitter generates no codec for them, and their vectors are left out here. The next pull request,
     * which lets a contract hold bytes, removes this.
     */
    val awaitingBytesInContracts: Set<String> = buildSet {
        fun fieldTypes(declaration: JsonObject): List<String> =
            (declaration["record"]?.asJsonArray?.toList() ?: declaration["union"]?.asJsonArray?.flatMap { it.asJsonObject["fields"].asJsonArray })
                .orEmpty().map { it.asJsonObject["type"].asString }
        fun parts(type: String) = type.split('<', '>', '?').filter { it.isNotEmpty() }
        do {
            val before = size
            for ((name, declaration) in allTypes) {
                if (fieldTypes(declaration).flatMap(::parts).any { it == "bytes" || it in this }) add(name)
            }
        } while (size > before)
        check(isNotEmpty()) { "No declared type holds bytes: remove this exclusion." }
    }

    /** The vector file's records, unions and enums, by name, without those [awaitingBytesInContracts]. */
    val types: Map<String, JsonObject> = allTypes - awaitingBytesInContracts

    /** The declared names a type expression uses. */
    fun declared(type: String): Set<String> = type.split('<', '>', '?').filter { it in types }.toSet()

    /** The declared names a type expression uses that are [awaitingBytesInContracts]. */
    fun declaredAwaitingBytes(type: String): Set<String> = type.split('<', '>', '?').filter { it in awaitingBytesInContracts }.toSet()

    /** A generated codec, as a reader and a writer of any value. */
    class Codec(val read: (OahuReader) -> Any, val write: (OahuWriter, Any) -> Unit)

    /** Each declared type's generated codec, by the type's name. */
    val codecs: Map<String, Codec> = mapOf(
        codec("Item", ItemCodec::read, ItemCodec::write),
        codec("Empty", EmptyCodec::read, EmptyCodec::write),
        codec("Tagged", TaggedCodec::read, TaggedCodec::write),
        codec("Pair", PairCodec::read, PairCodec::write),
        codec("Sampler", SamplerCodec::read, SamplerCodec::write),
        codec("Swatch", SwatchCodec::read, SwatchCodec::write),
        codec("Schedule", ScheduleCodec::read, ScheduleCodec::write),
        codec("Attachment", AttachmentCodec::read, AttachmentCodec::write),
        codec("Priority", PriorityCodec::read, PriorityCodec::write),
        codec("Solo", SoloCodec::read, SoloCodec::write),
        codec("Wide", WideCodec::read, WideCodec::write),
        codec("Point", PointCodec::read, PointCodec::write),
        codec("Screen", ScreenCodec::read, ScreenCodec::write),
        codec("Wrapper", WrapperCodec::read, WrapperCodec::write),
        codec("Paint", PaintCodec::read, PaintCodec::write),
        codec("Payload", PayloadCodec::read, PayloadCodec::write),
        codec("Row", RowCodec::read, RowCodec::write),
        codec("TaskRow", TaskRowCodec::read, TaskRowCodec::write),
        codec("Tree", TreeCodec::read, TreeCodec::write),
        codec("Link", LinkCodec::read, LinkCodec::write),
        codec("Marked", MarkedCodec::read, MarkedCodec::write),
        codec("DoublePoint", DoublePointCodec::read, DoublePointCodec::write),
        codec("Node", NodeCodec::read, NodeCodec::write),
        codec("Folder", FolderCodec::read, FolderCodec::write),
        codec("Shape", ShapeCodec::read, ShapeCodec::write),
        codec("Steps", StepsCodec::read, StepsCodec::write),
        codec("KeyedTree", KeyedTreeCodec::read, KeyedTreeCodec::write),
    )

    @Suppress("UNCHECKED_CAST")
    private fun <T : Any> codec(name: String, read: (OahuReader) -> T, write: (OahuWriter, T) -> Unit) =
        name to Codec(read) { writer, value -> write(writer, value as T) }

    fun reader(type: String): (OahuReader) -> Any? = when {
        type.endsWith('?') -> reader(type.dropLast(1)).let { item -> { reader -> reader.readNullable { checkNotNull(item(it)) } } }
        type.startsWith("list<") -> reader(type.removeSurrounding("list<", ">")).let { item -> { reader -> reader.readList(item) } }
        else -> when (type) {
            "bool" -> OahuReader::readBool
            "int" -> OahuReader::readInt
            "long" -> OahuReader::readLong
            "double" -> OahuReader::readDouble
            "string" -> OahuReader::readString
            "color" -> OahuReader::readColor
            else -> codecs.getValue(type).read
        }
    }

    fun writer(type: String): (OahuWriter, Any?) -> Unit = when {
        type.endsWith('?') -> writer(type.dropLast(1)).let { item -> { writer, value -> writer.writeNullable(value) { w, present -> item(w, present) } } }
        type.startsWith("list<") -> writer(type.removeSurrounding("list<", ">")).let { item ->
            { writer, value -> writer.writeList(value as List<*>) { w, each -> item(w, each) } }
        }
        else -> when (type) {
            "bool" -> { writer, value -> writer.writeBool(value as Boolean) }
            "int" -> { writer, value -> writer.writeInt(value as Int) }
            else -> codecs.getValue(type).write.let { write -> { writer, value -> write(writer, checkNotNull(value)) } }
        }
    }

    /** The value of the type that the JSON gives, built with the generated declarations. */
    fun build(type: String, json: JsonElement): Any? {
        if (type.endsWith('?')) return if (json.isJsonNull) null else build(type.dropLast(1), json)
        if (type.startsWith("list<")) return json.asJsonArray.map { build(type.removeSurrounding("list<", ">"), it) }
        return when (type) {
            "bool" -> json.asBoolean
            "int" -> json.asInt
            "long" -> json.asString.toLong()
            "double" -> Double.fromBits(java.lang.Long.parseUnsignedLong(json.asString, 16))
            "string" -> text(json)
            "instant" -> Instant.ofEpochMilli(json.asString.toLong())
            "duration" -> BigInteger(json.asString).multiply(BigInteger.valueOf(100)).divideAndRemainder(BigInteger.TEN.pow(9))
                .let { (seconds, nanos) -> Duration.ofSeconds(seconds.longValueExact(), nanos.longValueExact()) }
            "day" -> LocalDate.ofEpochDay(json.asLong)
            "time" -> LocalTime.ofNanoOfDay(json.asString.toLong() * 100)
            "color" -> json.asJsonObject.let { OahuColor(it["red"].asInt, it["green"].asInt, it["blue"].asInt, it["alpha"].asInt) }
            "bytes" -> OahuBytes(json.asString.hexToByteArray())
            else -> declared(types.getValue(type), json)
        }
    }

    private fun declared(type: JsonObject, json: JsonElement): Any {
        val name = type["name"].asString
        type["enum"]?.let { return Class.forName("$PACKAGE.$name").enumConstants.single { (it as Enum<*>).name == json.asString } }
        type["record"]?.let { return construct(Class.forName("$PACKAGE.$name"), it.asJsonArray, json.asJsonObject) }
        val (case, fields) = json.asJsonObject.entrySet().single()
        val declaration = type["union"].asJsonArray.map { it.asJsonObject }.single { it["name"].asString == case }
        return construct(Class.forName("$PACKAGE.$name\$$case"), declaration["fields"].asJsonArray, fields.asJsonObject)
    }

    // A data object for no fields, and the one constructor of a data class with the fields in order otherwise.
    private fun construct(type: Class<*>, fields: JsonArray, json: JsonObject): Any {
        if (fields.isEmpty) return type.getField("INSTANCE").get(null)
        val arguments = fields.map { it.asJsonObject }.map { build(it["type"].asString, json[it["name"].asString]) }
        return type.constructors.single().newInstance(*arguments.toTypedArray())
    }

    /** The JSON of a value, walked through the generated fields by name. */
    fun json(type: String, value: Any?): JsonElement {
        if (type.endsWith('?')) return if (value == null) JsonNull.INSTANCE else json(type.dropLast(1), value)
        if (type.startsWith("list<")) return JsonArray().apply { (value as List<*>).forEach { add(json(type.removeSurrounding("list<", ">"), it)) } }
        return when (type) {
            "bool" -> JsonPrimitive(value as Boolean)
            "int" -> JsonPrimitive(value as Int)
            "long" -> JsonPrimitive((value as Long).toString())
            "double" -> JsonPrimitive("%016x".format((value as Double).toRawBits()))
            "string" -> JsonPrimitive(value as String)
            "instant" -> JsonPrimitive((value as Instant).toEpochMilli().toString())
            "duration" -> (value as Duration).let {
                JsonPrimitive(BigInteger.valueOf(it.seconds).multiply(BigInteger.TEN.pow(9)).add(BigInteger.valueOf(it.nano.toLong())).divide(BigInteger.valueOf(100)).toString())
            }
            "day" -> JsonPrimitive((value as LocalDate).toEpochDay().toInt())
            "time" -> JsonPrimitive(((value as LocalTime).toNanoOfDay() / 100).toString())
            "color" -> (value as OahuColor).let {
                JsonObject().apply {
                    addProperty("red", it.red)
                    addProperty("green", it.green)
                    addProperty("blue", it.blue)
                    addProperty("alpha", it.alpha)
                }
            }
            "bytes" -> JsonPrimitive((value as OahuBytes).toByteArray().toHexString())
            else -> declaredJson(types.getValue(type), checkNotNull(value))
        }
    }

    private fun declaredJson(type: JsonObject, value: Any): JsonElement {
        val name = type["name"].asString
        type["enum"]?.let { return JsonPrimitive((value as Enum<*>).name) }
        type["record"]?.let {
            assertEquals(Class.forName("$PACKAGE.$name"), value.javaClass)
            return fieldsJson(it.asJsonArray, value)
        }
        val case = value.javaClass
        assertEquals(Class.forName("$PACKAGE.$name"), case.enclosingClass)
        val declaration = type["union"].asJsonArray.map { it.asJsonObject }.single { it["name"].asString == case.simpleName }
        return JsonObject().apply { add(case.simpleName, fieldsJson(declaration["fields"].asJsonArray, value)) }
    }

    // Each field by its generated name: a public field, or for a row's key, its getter.
    private fun fieldsJson(fields: JsonArray, value: Any) = JsonObject().apply {
        for (field in fields.map { it.asJsonObject }) {
            val member = lowerCamel(field["name"].asString)
            val held = runCatching { value.javaClass.getField(member).get(value) }
                .getOrElse { value.javaClass.getMethod("get" + member.replaceFirstChar(Char::uppercaseChar)).invoke(value) }
            add(field["name"].asString, json(field["type"].asString, held))
        }
    }

    /**
     * The JSON of a vector's value as [json] writes one, from the JSON alone and not through generated code: every
     * string a string, whether the file gives it as one or as code units, and fields and components in order.
     */
    fun normal(type: String, json: JsonElement): JsonElement {
        if (type.endsWith('?')) return if (json.isJsonNull) JsonNull.INSTANCE else normal(type.dropLast(1), json)
        if (type.startsWith("list<")) return JsonArray().apply { json.asJsonArray.forEach { add(normal(type.removeSurrounding("list<", ">"), it)) } }
        return when (type) {
            "bool" -> JsonPrimitive(json.asBoolean)
            "int", "day" -> JsonPrimitive(json.asInt)
            "long", "instant", "duration", "time" -> JsonPrimitive(json.asString.toLong().toString())
            "double" -> JsonPrimitive(json.asString.lowercase())
            "string" -> JsonPrimitive(text(json))
            "bytes" -> JsonPrimitive(json.asString.lowercase())
            "color" -> JsonObject().apply { listOf("red", "green", "blue", "alpha").forEach { addProperty(it, json.asJsonObject[it].asInt) } }
            else -> types.getValue(type).let { declaration ->
                when {
                    declaration.has("enum") -> JsonPrimitive(json.asString)
                    declaration.has("record") -> normalFields(declaration["record"].asJsonArray, json.asJsonObject)
                    else -> json.asJsonObject.entrySet().single().let { (case, fields) ->
                        val cases = declaration["union"].asJsonArray.map { it.asJsonObject }
                        JsonObject().apply { add(case, normalFields(cases.single { it["name"].asString == case }["fields"].asJsonArray, fields.asJsonObject)) }
                    }
                }
            }
        }
    }

    private fun normalFields(fields: JsonArray, json: JsonObject) = JsonObject().apply {
        for (field in fields.map { it.asJsonObject }) add(field["name"].asString, normal(field["type"].asString, json[field["name"].asString]))
    }

    private fun text(json: JsonElement): String =
        if (json.isJsonArray) String(CharArray(json.asJsonArray.size()) { json.asJsonArray[it].asInt.toChar() }) else json.asString

    /** The member name every emitter gives a contract name, as the build tool's NameTable.LowerCamel says. */
    fun lowerCamel(name: String): String {
        val run = name.takeWhile { it in 'A'..'Z' }.length
        if (run == 0) return name
        val lowered = if (run > 1 && run < name.length && name[run] in 'a'..'z') run - 1 else run
        return name.substring(0, lowered).lowercase() + name.substring(lowered)
    }
}
