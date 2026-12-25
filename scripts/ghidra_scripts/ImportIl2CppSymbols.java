// Imports tab-separated IL2CPP method symbols (hexVA<TAB>name) as labels into Ghidra.
//@category IL2CPP

import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.symbol.SourceType;
import ghidra.program.model.symbol.SymbolTable;

import java.io.BufferedReader;
import java.io.FileReader;

public class ImportIl2CppSymbols extends GhidraScript {
    @Override
    protected void run() throws Exception {
        String[] args = getScriptArgs();
        if (args.length < 1) {
            printerr("Usage: ImportIl2CppSymbols.java <symbols.tsv>");
            return;
        }
        String tsvPath = args[0];
        SymbolTable symTable = currentProgram.getSymbolTable();
        int count = 0;
        int errors = 0;

        println("Importing IL2CPP symbols from " + tsvPath + "...");
        try (BufferedReader br = new BufferedReader(new FileReader(tsvPath))) {
            String line;
            while ((line = br.readLine()) != null) {
                if (monitor.isCancelled()) break;
                int tab = line.indexOf('\t');
                if (tab <= 0) continue;
                String addrStr = line.substring(0, tab);
                int tab2 = line.indexOf('\t', tab + 1);
                String rawName = tab2 > 0 ? line.substring(tab + 1, tab2) : line.substring(tab + 1);
                String safeName = sanitize(rawName);
                try {
                    Address addr = toAddr(addrStr);
                    symTable.createLabel(addr, safeName, SourceType.IMPORTED);
                    count++;
                    if (count % 50000 == 0) {
                        println("  imported " + count + " symbols...");
                    }
                } catch (Exception e) {
                    errors++;
                }
            }
        }
        println("Done importing " + count + " symbols (" + errors + " errors).");
    }

    private static String sanitize(String s) {
        StringBuilder sb = new StringBuilder(s.length());
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                (c >= '0' && c <= '9') || c == '_' || c == '$' || c == '.') {
                sb.append(c);
            } else {
                sb.append('_');
            }
        }
        if (sb.length() > 200) {
            return sb.substring(0, 200);
        }
        return sb.toString();
    }
}
