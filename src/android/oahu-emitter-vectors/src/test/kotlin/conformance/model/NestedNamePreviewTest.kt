package conformance.model

import conformance.nested.Companion
import conformance.nested.OahuConnection
import conformance.nested.Preview
import conformance.nested.Shown
import org.junit.Assert.assertEquals
import org.junit.Test

/**
 * Models named as a model's nested classes, Preview and Companion: inside each, the nested class of its name hides
 * the model's own, and the preview factory still builds and returns the model. And a model named as the runtime's
 * OahuConnection, which its file imports under an alias, with names its preview's parameters have.
 */
class NestedNamePreviewTest {
    @Test
    fun a_model_named_preview_is_what_its_factory_returns() {
        val model: Preview = Preview.preview { setShown(Shown(3)) }

        assertEquals(Shown(3), model.shown)
        model._close()
    }

    @Test
    fun a_model_named_companion_is_what_its_factory_returns() {
        val model: Companion = Companion.preview {
            setTitle("first")
            onTitle { it.uppercase() }
        }

        model.title = "second"

        assertEquals("SECOND", model.title)
        model._close()
    }

    @Test
    fun a_model_named_as_the_runtimes_connection_is_the_model() {
        val handled = mutableListOf<Int>()
        val model: OahuConnection = OahuConnection.preview {
            setValue(3)
            onHandler { handled += it }
        }

        model.handler(5)

        assertEquals(3, model.value)
        assertEquals(listOf(5), handled)
        model._close()
    }
}
