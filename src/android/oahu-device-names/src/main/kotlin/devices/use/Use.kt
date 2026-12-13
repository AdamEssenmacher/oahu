package devices.use

/**
 * Uses each generated type and model of the module: builds each contract's model over a preview port, seeds each state
 * with a value of its type, which the type's codec writes and reads, and checks the model holds the value. Returns the
 * JVM name of each class it used, so a check that loads this object from a build's output sees each class load.
 */
public object Use {
    public fun all(): List<String> = records() + capitals() + enums() + unions() + models()

    private fun <T : Any> used(actual: T, expected: T): String {
        check(actual == expected) { "Read $actual, wrote $expected" }
        return actual.javaClass.name
    }

    private fun records(): List<String> {
        val model = devices.records.Records.preview {
            setAux(devices.records.Aux(0))
            setCon(devices.records.Con(1))
            setNul(devices.records.Nul(2))
            setPrn(devices.records.Prn(3))
            setCom1(devices.records.Com1(4))
            setCom2(devices.records.Com2(5))
            setCom3(devices.records.Com3(6))
            setCom4(devices.records.Com4(7))
            setCom5(devices.records.Com5(8))
            setCom6(devices.records.Com6(9))
            setCom7(devices.records.Com7(10))
            setCom8(devices.records.Com8(11))
            setCom9(devices.records.Com9(12))
            setLpt0(devices.records.Lpt0(13))
            setLpt1(devices.records.Lpt1(14))
            setLpt2(devices.records.Lpt2(15))
            setLpt3(devices.records.Lpt3(16))
            setLpt4(devices.records.Lpt4(17))
            setLpt5(devices.records.Lpt5(18))
            setLpt6(devices.records.Lpt6(19))
            setLpt7(devices.records.Lpt7(20))
            setLpt8(devices.records.Lpt8(21))
            setLpt9(devices.records.Lpt9(22))
        }
        return listOf(
            used(model.aux, devices.records.Aux(0)),
            used(model.con, devices.records.Con(1)),
            used(model.nul, devices.records.Nul(2)),
            used(model.prn, devices.records.Prn(3)),
            used(model.com1, devices.records.Com1(4)),
            used(model.com2, devices.records.Com2(5)),
            used(model.com3, devices.records.Com3(6)),
            used(model.com4, devices.records.Com4(7)),
            used(model.com5, devices.records.Com5(8)),
            used(model.com6, devices.records.Com6(9)),
            used(model.com7, devices.records.Com7(10)),
            used(model.com8, devices.records.Com8(11)),
            used(model.com9, devices.records.Com9(12)),
            used(model.lpt0, devices.records.Lpt0(13)),
            used(model.lpt1, devices.records.Lpt1(14)),
            used(model.lpt2, devices.records.Lpt2(15)),
            used(model.lpt3, devices.records.Lpt3(16)),
            used(model.lpt4, devices.records.Lpt4(17)),
            used(model.lpt5, devices.records.Lpt5(18)),
            used(model.lpt6, devices.records.Lpt6(19)),
            used(model.lpt7, devices.records.Lpt7(20)),
            used(model.lpt8, devices.records.Lpt8(21)),
            used(model.lpt9, devices.records.Lpt9(22)),
        )
    }

    private fun capitals(): List<String> {
        val model = devices.capitals.Capitals.preview {
            setAUX(devices.capitals.AUX(0))
            setCON(devices.capitals.CON(1))
            setNUL(devices.capitals.NUL(2))
            setPRN(devices.capitals.PRN(3))
            setCOM1(devices.capitals.COM1(4))
            setCOM2(devices.capitals.COM2(5))
            setCOM3(devices.capitals.COM3(6))
            setCOM4(devices.capitals.COM4(7))
            setCOM5(devices.capitals.COM5(8))
            setCOM6(devices.capitals.COM6(9))
            setCOM7(devices.capitals.COM7(10))
            setCOM8(devices.capitals.COM8(11))
            setCOM9(devices.capitals.COM9(12))
            setLPT0(devices.capitals.LPT0(13))
            setLPT1(devices.capitals.LPT1(14))
            setLPT2(devices.capitals.LPT2(15))
            setLPT3(devices.capitals.LPT3(16))
            setLPT4(devices.capitals.LPT4(17))
            setLPT5(devices.capitals.LPT5(18))
            setLPT6(devices.capitals.LPT6(19))
            setLPT7(devices.capitals.LPT7(20))
            setLPT8(devices.capitals.LPT8(21))
            setLPT9(devices.capitals.LPT9(22))
        }
        return listOf(
            used(model.aux, devices.capitals.AUX(0)),
            used(model.con, devices.capitals.CON(1)),
            used(model.nul, devices.capitals.NUL(2)),
            used(model.prn, devices.capitals.PRN(3)),
            used(model.com1, devices.capitals.COM1(4)),
            used(model.com2, devices.capitals.COM2(5)),
            used(model.com3, devices.capitals.COM3(6)),
            used(model.com4, devices.capitals.COM4(7)),
            used(model.com5, devices.capitals.COM5(8)),
            used(model.com6, devices.capitals.COM6(9)),
            used(model.com7, devices.capitals.COM7(10)),
            used(model.com8, devices.capitals.COM8(11)),
            used(model.com9, devices.capitals.COM9(12)),
            used(model.lpt0, devices.capitals.LPT0(13)),
            used(model.lpt1, devices.capitals.LPT1(14)),
            used(model.lpt2, devices.capitals.LPT2(15)),
            used(model.lpt3, devices.capitals.LPT3(16)),
            used(model.lpt4, devices.capitals.LPT4(17)),
            used(model.lpt5, devices.capitals.LPT5(18)),
            used(model.lpt6, devices.capitals.LPT6(19)),
            used(model.lpt7, devices.capitals.LPT7(20)),
            used(model.lpt8, devices.capitals.LPT8(21)),
            used(model.lpt9, devices.capitals.LPT9(22)),
        )
    }

    private fun enums(): List<String> {
        val model = devices.enums.Enums.preview {
            setAux(devices.enums.Aux.Second)
            setCon(devices.enums.Con.Second)
            setNul(devices.enums.Nul.Second)
            setPrn(devices.enums.Prn.Second)
            setCom1(devices.enums.Com1.Second)
            setCom2(devices.enums.Com2.Second)
            setCom3(devices.enums.Com3.Second)
            setCom4(devices.enums.Com4.Second)
            setCom5(devices.enums.Com5.Second)
            setCom6(devices.enums.Com6.Second)
            setCom7(devices.enums.Com7.Second)
            setCom8(devices.enums.Com8.Second)
            setCom9(devices.enums.Com9.Second)
            setLpt0(devices.enums.Lpt0.Second)
            setLpt1(devices.enums.Lpt1.Second)
            setLpt2(devices.enums.Lpt2.Second)
            setLpt3(devices.enums.Lpt3.Second)
            setLpt4(devices.enums.Lpt4.Second)
            setLpt5(devices.enums.Lpt5.Second)
            setLpt6(devices.enums.Lpt6.Second)
            setLpt7(devices.enums.Lpt7.Second)
            setLpt8(devices.enums.Lpt8.Second)
            setLpt9(devices.enums.Lpt9.Second)
        }
        return listOf(
            used(model.aux, devices.enums.Aux.Second),
            used(model.con, devices.enums.Con.Second),
            used(model.nul, devices.enums.Nul.Second),
            used(model.prn, devices.enums.Prn.Second),
            used(model.com1, devices.enums.Com1.Second),
            used(model.com2, devices.enums.Com2.Second),
            used(model.com3, devices.enums.Com3.Second),
            used(model.com4, devices.enums.Com4.Second),
            used(model.com5, devices.enums.Com5.Second),
            used(model.com6, devices.enums.Com6.Second),
            used(model.com7, devices.enums.Com7.Second),
            used(model.com8, devices.enums.Com8.Second),
            used(model.com9, devices.enums.Com9.Second),
            used(model.lpt0, devices.enums.Lpt0.Second),
            used(model.lpt1, devices.enums.Lpt1.Second),
            used(model.lpt2, devices.enums.Lpt2.Second),
            used(model.lpt3, devices.enums.Lpt3.Second),
            used(model.lpt4, devices.enums.Lpt4.Second),
            used(model.lpt5, devices.enums.Lpt5.Second),
            used(model.lpt6, devices.enums.Lpt6.Second),
            used(model.lpt7, devices.enums.Lpt7.Second),
            used(model.lpt8, devices.enums.Lpt8.Second),
            used(model.lpt9, devices.enums.Lpt9.Second),
        )
    }

    private fun unions(): List<String> {
        val model = devices.unions.Unions.preview {
            setAux(devices.unions.Aux.Case(0))
            setCon(devices.unions.Con.Case(1))
            setNul(devices.unions.Nul.Case(2))
            setPrn(devices.unions.Prn.Case(3))
            setCom1(devices.unions.Com1.Case(4))
            setCom2(devices.unions.Com2.Case(5))
            setCom3(devices.unions.Com3.Case(6))
            setCom4(devices.unions.Com4.Case(7))
            setCom5(devices.unions.Com5.Case(8))
            setCom6(devices.unions.Com6.Case(9))
            setCom7(devices.unions.Com7.Case(10))
            setCom8(devices.unions.Com8.Case(11))
            setCom9(devices.unions.Com9.Case(12))
            setLpt0(devices.unions.Lpt0.Case(13))
            setLpt1(devices.unions.Lpt1.Case(14))
            setLpt2(devices.unions.Lpt2.Case(15))
            setLpt3(devices.unions.Lpt3.Case(16))
            setLpt4(devices.unions.Lpt4.Case(17))
            setLpt5(devices.unions.Lpt5.Case(18))
            setLpt6(devices.unions.Lpt6.Case(19))
            setLpt7(devices.unions.Lpt7.Case(20))
            setLpt8(devices.unions.Lpt8.Case(21))
            setLpt9(devices.unions.Lpt9.Case(22))
        }
        return listOf(
            used(model.aux, devices.unions.Aux.Case(0)),
            used(model.con, devices.unions.Con.Case(1)),
            used(model.nul, devices.unions.Nul.Case(2)),
            used(model.prn, devices.unions.Prn.Case(3)),
            used(model.com1, devices.unions.Com1.Case(4)),
            used(model.com2, devices.unions.Com2.Case(5)),
            used(model.com3, devices.unions.Com3.Case(6)),
            used(model.com4, devices.unions.Com4.Case(7)),
            used(model.com5, devices.unions.Com5.Case(8)),
            used(model.com6, devices.unions.Com6.Case(9)),
            used(model.com7, devices.unions.Com7.Case(10)),
            used(model.com8, devices.unions.Com8.Case(11)),
            used(model.com9, devices.unions.Com9.Case(12)),
            used(model.lpt0, devices.unions.Lpt0.Case(13)),
            used(model.lpt1, devices.unions.Lpt1.Case(14)),
            used(model.lpt2, devices.unions.Lpt2.Case(15)),
            used(model.lpt3, devices.unions.Lpt3.Case(16)),
            used(model.lpt4, devices.unions.Lpt4.Case(17)),
            used(model.lpt5, devices.unions.Lpt5.Case(18)),
            used(model.lpt6, devices.unions.Lpt6.Case(19)),
            used(model.lpt7, devices.unions.Lpt7.Case(20)),
            used(model.lpt8, devices.unions.Lpt8.Case(21)),
            used(model.lpt9, devices.unions.Lpt9.Case(22)),
        )
    }

    private fun models(): List<String> = listOf(
        devices.models.Aux.preview { setShown(0) }.let { used(it.shown, 0); it.javaClass.name },
        devices.models.Con.preview { setShown(1) }.let { used(it.shown, 1); it.javaClass.name },
        devices.models.Nul.preview { setShown(2) }.let { used(it.shown, 2); it.javaClass.name },
        devices.models.Prn.preview { setShown(3) }.let { used(it.shown, 3); it.javaClass.name },
        devices.models.Com1.preview { setShown(4) }.let { used(it.shown, 4); it.javaClass.name },
        devices.models.Com2.preview { setShown(5) }.let { used(it.shown, 5); it.javaClass.name },
        devices.models.Com3.preview { setShown(6) }.let { used(it.shown, 6); it.javaClass.name },
        devices.models.Com4.preview { setShown(7) }.let { used(it.shown, 7); it.javaClass.name },
        devices.models.Com5.preview { setShown(8) }.let { used(it.shown, 8); it.javaClass.name },
        devices.models.Com6.preview { setShown(9) }.let { used(it.shown, 9); it.javaClass.name },
        devices.models.Com7.preview { setShown(10) }.let { used(it.shown, 10); it.javaClass.name },
        devices.models.Com8.preview { setShown(11) }.let { used(it.shown, 11); it.javaClass.name },
        devices.models.Com9.preview { setShown(12) }.let { used(it.shown, 12); it.javaClass.name },
        devices.models.Lpt0.preview { setShown(13) }.let { used(it.shown, 13); it.javaClass.name },
        devices.models.Lpt1.preview { setShown(14) }.let { used(it.shown, 14); it.javaClass.name },
        devices.models.Lpt2.preview { setShown(15) }.let { used(it.shown, 15); it.javaClass.name },
        devices.models.Lpt3.preview { setShown(16) }.let { used(it.shown, 16); it.javaClass.name },
        devices.models.Lpt4.preview { setShown(17) }.let { used(it.shown, 17); it.javaClass.name },
        devices.models.Lpt5.preview { setShown(18) }.let { used(it.shown, 18); it.javaClass.name },
        devices.models.Lpt6.preview { setShown(19) }.let { used(it.shown, 19); it.javaClass.name },
        devices.models.Lpt7.preview { setShown(20) }.let { used(it.shown, 20); it.javaClass.name },
        devices.models.Lpt8.preview { setShown(21) }.let { used(it.shown, 21); it.javaClass.name },
        devices.models.Lpt9.preview { setShown(22) }.let { used(it.shown, 22); it.javaClass.name },
    )
}
