// Disassembles (if needed) and decompiles one or more hex virtual addresses to pseudo-C.
//@category IL2CPP

import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileResults;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.listing.Function;

public class DecompileByAddress extends GhidraScript {
    @Override
    protected void run() throws Exception {
        String[] args = getScriptArgs();
        if (args.length < 1) {
            printerr("Usage: DecompileByAddress.java <hexVA> [hexVA2 ...]");
            return;
        }

        DecompInterface decomp = new DecompInterface();
        decomp.openProgram(currentProgram);
        try {
            for (String arg : args) {
                Address addr = toAddr(arg);
                Function fn = getFunctionAt(addr);
                if (fn == null) {
                    disassemble(addr);
                    fn = createFunction(addr, null);
                }
                if (fn == null) {
                    println("// === FAILED to create function at " + arg + " ===");
                    continue;
                }
                println("// ============================================================");
                println("// " + fn.getName() + " @ " + arg);
                println("// ============================================================");
                DecompileResults res = decomp.decompileFunction(fn, 60, monitor);
                if (res != null && res.decompileCompleted()) {
                    println(res.getDecompiledFunction().getC());
                } else {
                    println("// Decompilation failed: " + (res != null ? res.getErrorMessage() : "null"));
                }
            }
        } finally {
            decomp.dispose();
        }
    }
}
