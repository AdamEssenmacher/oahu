package com.adamessenmacher.oahu.abi

import java.lang.reflect.Method
import java.lang.reflect.Modifier
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The names and descriptors the Android host binds and calls by JNI. A rename fails here, before an emulator. */
class JniNamesTest {
    @Test
    fun thePortAndTheSinkHaveTheNamesTheHostBinds() {
        assertEquals(
            setOf(
                "connect(Lcom/adamessenmacher/oahu/abi/OahuSink;)V",
                "subscribe(I)V",
                "unsubscribe(I)V",
                "run(ILjava/nio/ByteBuffer;)V",
                "runAwaited(IJLjava/nio/ByteBuffer;)Z",
                "cancel(J)V",
                "reportFault(Ljava/lang/String;)V",
            ),
            instanceMethods(OahuPort::class.java),
        )
        assertEquals(
            setOf("receive(ILjava/nio/ByteBuffer;)V", "complete(J)V"),
            instanceMethods(OahuSink::class.java),
        )
    }

    private fun instanceMethods(type: Class<*>): Set<String> {
        assertTrue(type.isInterface && Modifier.isPublic(type.modifiers))
        return type.declaredMethods.filter { Modifier.isPublic(it.modifiers) }.map { it.jni() }.toSet()
    }

    private fun Method.jni() = name + "(" + parameterTypes.joinToString("") { it.descriptor() } + ")" +
        returnType.descriptor()

    private fun Class<*>.descriptor(): String = when {
        this == Void.TYPE -> "V"
        this == java.lang.Long.TYPE -> "J"
        this == Integer.TYPE -> "I"
        this == java.lang.Boolean.TYPE -> "Z"
        isArray -> "[" + checkNotNull(componentType).descriptor()
        else -> "L" + name.replace('.', '/') + ";"
    }
}
