package com.adamessenmacher.oahu.runtime

import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonNull
import com.google.gson.JsonObject
import com.google.gson.JsonPrimitive
import java.time.Instant
import java.time.LocalDate
import java.time.LocalTime

/**
 * Stands in for generated codecs by following the field and case declarations in vectors.json.
 * The runtime owns the bytes, bounds checks and depth counter. JSON stays in the test project.
 */
internal class VectorCodec(types: JsonArray) {
    private val declarations = types.map { it.asJsonObject }.associateBy { it["name"].asString }

    fun read(reader: OahuReader, type: String): JsonElement =
        DeepRecursiveFunction<String, JsonElement> { readValue(reader, it) }(type)

    private suspend fun DeepRecursiveScope<String, JsonElement>.readValue(
        reader: OahuReader,
        type: String,
    ): JsonElement {
        if (type.endsWith('?')) {
            return reader.readNullable { callRecursive(type.dropLast(1)) } ?: JsonNull.INSTANCE
        }
        if (type.startsWith("list<")) {
            val itemType = type.removeSurrounding("list<", ">")
            return JsonArray().apply { reader.readList { callRecursive(itemType) }.forEach { add(it) } }
        }
        if (type.startsWith("batch<")) {
            val rowType = type.removeSurrounding("batch<", ">")
            val operations = reader.readBatch { callRecursive(rowType) }
            return JsonArray().apply { operations.forEach { add(operationJson(it)) } }
        }

        return when (type) {
            "varuint" -> JsonPrimitive(reader.readVarUInt().toString())
            "count" -> JsonPrimitive(reader.readCount())
            "bool" -> JsonPrimitive(reader.readBool())
            "int" -> JsonPrimitive(reader.readInt())
            "long" -> JsonPrimitive(reader.readLong().toString())
            "double" -> JsonPrimitive(reader.readDouble().toRawBits().toHexString())
            "string" -> JsonPrimitive(reader.readString())
            "bytes" -> JsonPrimitive(reader.readBytes().toByteArray().toHexString())
            "instant" -> JsonPrimitive(reader.readInstant().toEpochMilli().toString())
            "duration" -> JsonPrimitive(reader.readDurationTicks().toString())
            "day" -> JsonPrimitive(reader.readDay().toEpochDay())
            "time" -> JsonPrimitive((reader.readTime().toNanoOfDay() / 100).toString())
            "color" -> reader.readColor().let { color ->
                JsonObject().apply {
                    addProperty("red", color.red)
                    addProperty("green", color.green)
                    addProperty("blue", color.blue)
                    addProperty("alpha", color.alpha)
                }
            }
            "unit" -> JsonNull.INSTANCE
            else -> readDeclared(reader, declarations.getValue(type))
        }
    }

    private suspend fun DeepRecursiveScope<String, JsonElement>.readDeclared(
        reader: OahuReader,
        declaration: JsonObject,
    ): JsonElement {
        suspend fun DeepRecursiveScope<String, JsonElement>.fields(items: JsonArray) = JsonObject().apply {
            for (item in items) {
                val field = item.asJsonObject
                add(field["name"].asString, callRecursive(field["type"].asString))
            }
        }

        return when {
            declaration.has("enum") -> {
                val names = declaration["enum"].asJsonArray
                names[reader.readIndex(names.size())]
            }
            declaration.has("record") -> reader.nested { fields(declaration["record"].asJsonArray) }
            else -> reader.nested {
                val cases = declaration["union"].asJsonArray
                val case = cases[reader.readIndex(cases.size())].asJsonObject
                JsonObject().apply { add(case["name"].asString, fields(case["fields"].asJsonArray)) }
            }
        }
    }

    private data class WriteValue(val type: String, val value: JsonElement)

    fun write(writer: OahuWriter, type: String, value: JsonElement) =
        DeepRecursiveFunction<WriteValue, Unit> { (type, value) -> writeValue(writer, type, value) }(WriteValue(type, value))

    private suspend fun DeepRecursiveScope<WriteValue, Unit>.writeValue(
        writer: OahuWriter,
        type: String,
        value: JsonElement,
    ) {
        if (type.endsWith('?')) {
            writer.writeNullable(value.takeUnless { it.isJsonNull }) { _, item -> callRecursive(WriteValue(type.dropLast(1), item)) }
            return
        }
        if (type.startsWith("list<")) {
            val itemType = type.removeSurrounding("list<", ">")
            writer.writeList(value.asJsonArray.asList()) { _, item -> callRecursive(WriteValue(itemType, item)) }
            return
        }
        if (type.startsWith("batch<")) {
            val rowType = type.removeSurrounding("batch<", ">")
            val union = declarations.getValue(rowType).has("union")
            fun key(row: JsonElement): String {
                val fields = if (union) row.asJsonObject.entrySet().single().value else row
                return text(fields.asJsonObject["Key"])
            }
            writer.writeBatch(value.asJsonArray.map(::operation), ::key) { _, row -> callRecursive(WriteValue(rowType, row)) }
            return
        }

        when (type) {
            "varuint" -> writer.writeVarUInt(value.asString.toULong())
            "count" -> writer.writeCount(value.asInt)
            "bool" -> writer.writeBool(value.asBoolean)
            "int" -> writer.writeInt(value.asInt)
            "long" -> writer.writeLong(value.asString.toLong())
            "double" -> writer.writeDouble(Double.fromBits(value.asString.hexToLong()))
            "string" -> writer.writeString(text(value))
            "bytes" -> writer.writeBytes(OahuBytes(value.asString.hexToByteArray()))
            "instant" -> writer.writeInstant(Instant.ofEpochMilli(value.asString.toLong()))
            "duration" -> writer.writeDurationTicks(value.asString.toLong())
            "day" -> writer.writeDay(LocalDate.ofEpochDay(value.asLong))
            "time" -> writer.writeTime(LocalTime.ofNanoOfDay(value.asString.toLong() * 100))
            "color" -> with(value.asJsonObject) {
                writer.writeColor(OahuColor(get("red").asInt, get("green").asInt, get("blue").asInt, get("alpha").asInt))
            }
            "unit" -> check(value.isJsonNull)
            else -> writeDeclared(writer, declarations.getValue(type), value)
        }
    }

    private suspend fun DeepRecursiveScope<WriteValue, Unit>.writeDeclared(
        writer: OahuWriter,
        declaration: JsonObject,
        value: JsonElement,
    ) {
        suspend fun DeepRecursiveScope<WriteValue, Unit>.fields(items: JsonArray, values: JsonObject) {
            for (item in items) {
                val field = item.asJsonObject
                callRecursive(WriteValue(field["type"].asString, values[field["name"].asString]))
            }
        }

        when {
            declaration.has("enum") -> {
                val names = declaration["enum"].asJsonArray
                writer.writeIndex(names.indexOf(value), names.size())
            }
            declaration.has("record") -> writer.nested {
                fields(declaration["record"].asJsonArray, value.asJsonObject)
            }
            else -> writer.nested {
                val (name, payload) = value.asJsonObject.entrySet().single()
                val cases = declaration["union"].asJsonArray
                val index = cases.indexOfFirst { it.asJsonObject["name"].asString == name }
                writer.writeIndex(index, cases.size())
                fields(cases[index].asJsonObject["fields"].asJsonArray, payload.asJsonObject)
            }
        }
    }

    private fun operation(value: JsonElement): ListOp<JsonElement> {
        val (name, body) = value.asJsonObject.entrySet().single()
        val fields = body.asJsonObject
        return when (name) {
            "insert" -> ListOp.Insert(fields["index"].asInt, fields["item"])
            "remove" -> ListOp.Remove(fields["index"].asInt)
            "move" -> ListOp.Move(fields["from"].asInt, fields["to"].asInt)
            "replace" -> ListOp.Replace(fields["index"].asInt, fields["item"])
            "clear" -> ListOp.Clear
            else -> error("Unknown operation $name")
        }
    }

    private fun operationJson(op: ListOp<JsonElement>): JsonObject {
        val body = JsonObject()
        fun indexed(name: String, index: Int, item: JsonElement? = null): String {
            body.addProperty("index", index)
            if (item != null) body.add("item", item)
            return name
        }
        val name = when (op) {
            is ListOp.Insert -> indexed("insert", op.index, op.item)
            is ListOp.Remove -> indexed("remove", op.index)
            is ListOp.Move -> {
                body.addProperty("from", op.from)
                body.addProperty("to", op.to)
                "move"
            }
            is ListOp.Replace -> indexed("replace", op.index, op.item)
            ListOp.Clear -> "clear"
        }
        return JsonObject().apply { add(name, body) }
    }

    // An array of UTF-16 code units preserves lone surrogates through the JSON parser.
    private fun text(value: JsonElement): String =
        if (value.isJsonArray) value.asJsonArray.map { it.asInt.toChar() }.joinToString("")
        else value.asString
}
