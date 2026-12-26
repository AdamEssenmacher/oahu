package com.adamessenmacher.referenceapp

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

class GalleryHistoryTest {
    private val history = GalleryHistory().apply { tab = Tab.Projects }
    private val removed = mutableListOf<String>()
    private fun backAction() = history.backAction({ it() }, removed::add)

    @Test fun backAndUpBeforeRecompositionPopOnlyOnce() {
        history.push(Tab.Projects, Page.Agenda)
        val action = backAction()
        action()
        action()
        assertNull(history.top(Tab.Projects))
        assertEquals(Tab.Projects, history.tab)
        assertEquals(listOf("Projects:1:null"), removed)
        backAction().invoke()
        assertEquals(Tab.Explore, history.tab)
    }

    @Test fun aStaleCallbackCannotRemoveAReplacementVisitOrItsSavedState() {
        history.push(Tab.Projects, Page.Agenda)
        val old = backAction()
        history.clear(Tab.Projects) {}
        history.push(Tab.Projects, Page.Agenda)
        old()
        assertSame(Page.Agenda, history.top(Tab.Projects))
        assertTrue(removed.isEmpty())
    }

    @Test fun aTabChangeRetiresBackEvenWhenTheOldPageIsStillThere() {
        history.push(Tab.Projects, Page.Inbox)
        val old = backAction()
        history.tab = Tab.Favorites
        old()
        assertSame(Page.Inbox, history.top(Tab.Projects))
        assertEquals(Tab.Favorites, history.tab)
        assertTrue(removed.isEmpty())
    }

    @Test fun aDeferredPopCannotRemoveANewerLink() {
        history.push(Tab.Projects, Page.Task("proof", request = 1))
        lateinit var finish: () -> Unit
        history.backAction({ finish = it }, removed::add).invoke()
        history.clear(Tab.Projects) {}
        val next = Page.Task("proof", request = 2)
        history.push(Tab.Projects, next)
        finish()
        assertSame(next, history.top(Tab.Projects))
        assertTrue(removed.isEmpty())
        backAction().invoke()
        assertEquals(listOf("Projects:1:2"), removed)
    }
}
