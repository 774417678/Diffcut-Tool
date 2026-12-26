package io.diffcut.mobile;

import android.content.Context;
import android.content.SharedPreferences;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.*;
import org.json.JSONObject;

/** Named snapshots shared by the global and per-game editors, never active overrides. */
final class PadPresets {
    private static final int MAX=32, MAX_TOTAL=2*1024*1024;
    private final SharedPreferences prefs;

    static final class Entry {
        final String key,name;
        final JSONObject profile;
        Entry(String key,String name,JSONObject profile) { this.key=key;this.name=name;this.profile=profile; }
    }
    PadPresets(Context context) { prefs=context.getSharedPreferences("pad_presets",Context.MODE_PRIVATE); }

    List<Entry> entries() {
        List<Entry> result=new ArrayList<>();
        for(Map.Entry<String,?> row:prefs.getAll().entrySet()) try {
            JSONObject item=new JSONObject((String)row.getValue());
            JSONObject profile=item.getJSONObject("profile");
            PadConfig.validate(profile);
            result.add(new Entry(row.getKey(),item.getString("name"),profile));
        } catch(Exception ignored) { /* One invalid entry must not hide the remaining presets. */ }
        result.sort(Comparator.comparing((Entry item)->item.name,String.CASE_INSENSITIVE_ORDER).thenComparing(item->item.key));
        return result;
    }

    void save(Entry existing,String name,JSONObject draft) throws Exception {
        name=name.trim();
        if(name.isEmpty() || name.length()>32 || name.codePoints().anyMatch(Character::isISOControl))
            throw new IOException("预设名称需为 1–32 个字符，不能换行");
        for(Entry entry:entries()) {
            if(entry.name.equalsIgnoreCase(name) && (existing==null || !entry.key.equals(existing.key)))
                throw new IOException("已有同名预设，可在该预设中选择覆盖");
        }
        Map<String,?> raw=prefs.getAll();
        if(existing==null && raw.size()>=MAX) throw new IOException("最多保存 32 份预设，请先删除不需要的预设");
        if(existing!=null && !raw.containsKey(existing.key)) throw new IOException("该预设已不存在");
        String key=existing==null?UUID.randomUUID().toString():existing.key;
        JSONObject profile=new JSONObject(PadConfig.snapshot(draft));
        String value=new JSONObject().put("name",name).put("profile",profile).toString();
        long total=bytes(value);
        for(Map.Entry<String,?> entry:raw.entrySet())
            if(!entry.getKey().equals(key) && entry.getValue() instanceof String) total+=bytes((String)entry.getValue());
        if(total>MAX_TOTAL) throw new IOException("预设空间不足，请先删除不需要的预设");
        if(!prefs.edit().putString(key,value).commit()) throw new IOException("保存预设失败");
    }
    private static int bytes(String value) { return value.getBytes(StandardCharsets.UTF_8).length; }
    void delete(Entry entry) throws IOException {
        if(!prefs.edit().remove(entry.key).commit()) throw new IOException("删除预设失败");
    }
}
