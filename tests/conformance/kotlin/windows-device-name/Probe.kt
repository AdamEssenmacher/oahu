package devicecheck

fun main() {
    check(Aux(42).value == 42)
    println(Aux::class.java.name)
}
