package com.adamessenmacher.oahu.compose.abi

import java.lang.reflect.Method
import java.lang.reflect.Modifier
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The names and descriptors the Android host resolves by JNI. A rename fails here, before an emulator. */
class JniNamesTest {
    @Test
    fun theProviderHandleAndRegistryHaveTheNamesTheHostLooksUp() {
        assertEquals(
            setOf(
                "getContractHash()J",
                "createScreen(Landroid/content/Context;Lcom/adamessenmacher/oahu/abi/OahuPort;)" +
                    "Lcom/adamessenmacher/oahu/compose/abi/OahuScreenHandle;",
            ),
            instanceMethods("com.adamessenmacher.oahu.compose.abi.OahuScreenProvider", interfaceExpected = true),
        )
        assertEquals(
            setOf("getView()Landroid/view/View;", "close()V"),
            instanceMethods("com.adamessenmacher.oahu.compose.abi.OahuScreenHandle", interfaceExpected = true),
        )
        val mounts = Class.forName("com.adamessenmacher.oahu.compose.abi.OahuMounts")
        val statics = mounts.declaredMethods
            .filter { Modifier.isStatic(it.modifiers) && Modifier.isPublic(it.modifiers) }
            .map { it.jni() }.toSet()
        assertEquals(
            setOf("register(Lcom/adamessenmacher/oahu/compose/abi/OahuScreenHandle;)J", "unregister(J)V"),
            statics,
        )
    }

    private fun instanceMethods(name: String, interfaceExpected: Boolean): Set<String> {
        val type = Class.forName(name)
        assertEquals(interfaceExpected, type.isInterface)
        assertTrue(Modifier.isPublic(type.modifiers))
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
