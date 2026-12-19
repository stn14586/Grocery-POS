package com.vsv.bill;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertTrue;

import org.junit.Test;

public class CompatTest {
    @Test
    public void matchingVersionsMaySync() {
        assertEquals(Compat.OK, Compat.check(2, 1, 2, 1));
        assertEquals(Compat.OK, Compat.check(2, 2, 2, 2));
    }

    @Test
    public void outdatedAppIsToldToUpdate() {
        assertEquals(Compat.UPDATE_APP, Compat.check(3, 3, 2, 1));
        assertTrue(Compat.message(Compat.UPDATE_APP).startsWith("Please update the app"));
    }

    @Test
    public void newerPcThatStillAcceptsThisAppIsFine() {
        assertEquals(Compat.OK, Compat.check(5, 2, 2, 1));
    }

    @Test
    public void outdatedPcIsNamed() {
        assertEquals(Compat.UPDATE_PC, Compat.check(1, 1, 3, 2));
        assertTrue(Compat.message(Compat.UPDATE_PC).contains("shop PC"));
    }

    @Test
    public void thisAppWorksWithThePcFromBeforeTheCheck() {
        assertEquals(Compat.OK, Compat.check(1, 1));
    }
}
