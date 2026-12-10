package com.adamessenmacher.oahu.runtime

import java.io.File
import java.util.concurrent.TimeUnit
import kotlin.system.exitProcess
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class FatalReporterTest {
    @Test
    fun aThrowingReporterStopsOnlyTheProbeJvm() {
        val classpath = listOf(ReporterProbe::class.java, OahuConnection::class.java, Unit::class.java)
            .joinToString(File.pathSeparator) { File(it.protectionDomain.codeSource.location.toURI()).path }
        val java = File(System.getProperty("java.home"), "bin/java").path
        val process = ProcessBuilder(java, "-cp", classpath, ReporterProbe::class.java.name)
            .redirectError(ProcessBuilder.Redirect.INHERIT).start()
        try {
            assertTrue("Probe did not halt", process.waitFor(15, TimeUnit.SECONDS))
            assertEquals("reporting", process.inputStream.bufferedReader().readText().trim())
            assertEquals(1, process.exitValue())
        } finally {
            if (process.isAlive) process.destroyForcibly()
        }
    }
}

internal object ReporterProbe {
    @JvmStatic
    fun main(args: Array<String>) {
        val host = TestPort()
        OahuConnection(host)
        host.onFault = {
            println("reporting")
            error("Broken reporter")
        }
        try {
            host.send(1)
        } catch (_: Throwable) {
            exitProcess(2)
        }
        exitProcess(3)
    }
}
