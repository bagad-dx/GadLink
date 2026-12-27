package com.gadlink.touchpad;

import android.app.Activity;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.os.Bundle;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** GadLink Touchpad: HP mengendalikan PC lewat server touchpad GadLink. */
public class MainActivity extends Activity {
    private final ExecutorService net = Executors.newSingleThreadExecutor();
    private EditText ipField;
    private EditText tokenField;
    private EditText textField;
    private TextView status;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        SharedPreferences prefs = getSharedPreferences("gadlink", MODE_PRIVATE);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.parseColor("#0B1220"));
        root.setPadding(36, 36, 36, 36);

        TextView title = new TextView(this);
        title.setText("GadLink Touchpad");
        title.setTextColor(Color.parseColor("#5EEAD4"));
        title.setTextSize(24);
        root.addView(title);

        status = new TextView(this);
        status.setText("Isi IP PC + token dari menu HP GadLink, lalu Simpan. "
                + "Di GadLink PC klik Nyalakan touchpad dulu.");
        status.setTextColor(Color.parseColor("#94A3B8"));
        status.setPadding(0, 12, 0, 20);
        root.addView(status);

        ipField = field("IP PC, contoh 192.168.100.10");
        ipField.setText(prefs.getString("ip", ""));
        root.addView(ipField);
        tokenField = field("Token dari alamat touchpad GadLink (sesudah t=)");
        tokenField.setText(prefs.getString("token", ""));
        root.addView(tokenField);

        Button scan = button("Scan PC di WiFi");
        scan.setOnClickListener(v -> scanPcs(prefs));
        root.addView(scan);

        Button save = button("Simpan & sambungkan");
        save.setOnClickListener(v -> {
            prefs.edit()
                    .putString("ip", ipField.getText().toString().trim())
                    .putString("token", tokenField.getText().toString().trim())
                    .apply();
            status.setText("Tersimpan. Geser jari di kotak bawah untuk gerakkan kursor PC.");
            Toast.makeText(this, "Tersimpan", Toast.LENGTH_SHORT).show();
        });
        root.addView(save);

        TextView pad = new TextView(this);
        pad.setText("Geser jari = kursor PC\nKetuk = klik kiri · tahan = klik kanan\nDua jari geser = scroll");
        pad.setTextColor(Color.parseColor("#5EEAD4"));
        pad.setGravity(Gravity.CENTER);
        pad.setTextSize(17);
        pad.setBackgroundColor(Color.parseColor("#111C30"));
        LinearLayout.LayoutParams padParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f);
        padParams.setMargins(0, 28, 0, 20);
        pad.setLayoutParams(padParams);
        pad.setOnTouchListener(new PadListener());
        root.addView(pad);

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        Button left = button("Klik kiri");
        left.setOnClickListener(v -> post("/click?b=0", ""));
        Button right = button("Klik kanan");
        right.setOnClickListener(v -> post("/click?b=1", ""));
        Button up = button("Scroll atas");
        up.setOnClickListener(v -> post("/scroll?d=240", ""));
        Button down = button("Scroll bawah");
        down.setOnClickListener(v -> post("/scroll?d=-240", ""));
        for (Button b : new Button[]{left, right, up, down}) {
            b.setLayoutParams(new LinearLayout.LayoutParams(0,
                    LinearLayout.LayoutParams.WRAP_CONTENT, 1f));
        }
        row.addView(left);
        row.addView(right);
        row.addView(up);
        row.addView(down);
        root.addView(row);

        textField = field("Ketik untuk PC (langsung terkirim)...");
        // No composing/suggestions: Gboard otherwise holds characters
        // back and the watcher only fires in batches, not real-time.
        textField.setInputType(android.text.InputType.TYPE_CLASS_TEXT
                | android.text.InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
                | android.text.InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD);
        // Real-time typing: every new character goes straight to the PC,
        // deletions send Backspace, like a real keyboard.
        textField.addTextChangedListener(new android.text.TextWatcher() {
            private String before = "";
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {
                before = s.toString();
            }
            @Override public void onTextChanged(CharSequence s, int start, int beforeCount, int count) {
                String now = s.toString();
                if (now.length() > before.length() && now.startsWith(before)) {
                    post("/type", now.substring(before.length()));
                } else if (now.length() < before.length() && before.startsWith(now)) {
                    for (int i = 0; i < before.length() - now.length(); i++)
                        post("/key?vk=8", "");
                } else if (!now.equals(before)) {
                    // Edited in the middle: resend the changed tail.
                    int common = 0;
                    while (common < Math.min(before.length(), now.length())
                            && before.charAt(common) == now.charAt(common)) common++;
                    for (int i = common; i < before.length(); i++) post("/key?vk=8", "");
                    if (now.length() > common) post("/type", now.substring(common));
                }
            }
            @Override public void afterTextChanged(android.text.Editable s) { }
        });
        root.addView(textField);
        LinearLayout row2 = new LinearLayout(this);
        row2.setOrientation(LinearLayout.HORIZONTAL);
        Button send = button("Kirim teks");
        send.setOnClickListener(v -> {
            // Text already sent per character; just clear the field
            // without triggering backspaces.
            textField.setText("");
        });
        Button enter = button("Enter");
        enter.setOnClickListener(v -> post("/key?vk=13", ""));
        Button del = button("Hapus");
        del.setOnClickListener(v -> post("/key?vk=8", ""));
        for (Button b : new Button[]{send, enter, del}) {
            b.setLayoutParams(new LinearLayout.LayoutParams(0,
                    LinearLayout.LayoutParams.WRAP_CONTENT, 1f));
        }
        row2.addView(send);
        row2.addView(enter);
        row2.addView(del);
        root.addView(row2);

        Button download = button("Unduh file dari PC");
        download.setOnClickListener(v -> {
            String ip = prefs.getString("ip", "");
            String token = prefs.getString("token", "");
            if (ip.isEmpty() || token.isEmpty()) {
                status.setText("Isi IP dan token dulu, lalu Simpan.");
                return;
            }
            String url = "http://" + ip + ":47823/download?t=" + token;
            startActivity(new android.content.Intent(
                    android.content.Intent.ACTION_VIEW, android.net.Uri.parse(url)));
        });
        root.addView(download);

        setContentView(root);
    }

    // Broadcast GADLINK_SCAN on UDP 47824; every GadLink PC with its
    // touchpad on replies with name|LAN IP|port (never the token).
    // One PC found: fill the IP right away. Several: pick from a list.
    private void scanPcs(SharedPreferences prefs) {
        status.setText("Mencari PC GadLink di WiFi...");
        net.execute(() -> {
            LinkedHashMap<String, String> found = new LinkedHashMap<>();
            try (DatagramSocket socket = new DatagramSocket()) {
                socket.setBroadcast(true);
                socket.setSoTimeout(400);
                byte[] payload = "GADLINK_SCAN".getBytes(StandardCharsets.US_ASCII);
                DatagramPacket request = new DatagramPacket(payload, payload.length,
                        InetAddress.getByName("255.255.255.255"), 47824);
                socket.send(request);
                long deadline = System.currentTimeMillis() + 3000;
                byte[] buffer = new byte[512];
                while (System.currentTimeMillis() < deadline) {
                    DatagramPacket reply = new DatagramPacket(buffer, buffer.length);
                    try {
                        socket.receive(reply);
                    } catch (java.net.SocketTimeoutException e) {
                        continue;
                    }
                    String text = new String(reply.getData(), 0, reply.getLength(),
                            StandardCharsets.UTF_8).trim();
                    String[] parts = text.split("\\|");
                    if (parts.length == 4 && parts[0].equals("GADLINK_PC")) {
                        String ip = parts[2].isEmpty()
                                ? reply.getAddress().getHostAddress() : parts[2];
                        found.put(ip, parts[1] + " (" + ip + ")");
                    }
                }
            } catch (Exception e) {
                runOnUiThread(() -> status.setText(
                        "Scan gagal. Pastikan HP dan PC satu WiFi."));
                return;
            }
            runOnUiThread(() -> {
                if (found.isEmpty()) {
                    status.setText("PC tidak ditemukan. Pastikan GadLink di PC nyala, "
                            + "touchpad-nya aktif, dan HP-PC satu WiFi.");
                } else if (found.size() == 1) {
                    String ip = found.keySet().iterator().next();
                    applyScannedIp(prefs, ip, found.get(ip));
                } else {
                    ArrayList<String> ips = new ArrayList<>(found.keySet());
                    CharSequence[] labels = found.values().toArray(new CharSequence[0]);
                    new android.app.AlertDialog.Builder(this)
                            .setTitle("Pilih PC")
                            .setItems(labels, (dialog, which) ->
                                    applyScannedIp(prefs, ips.get(which), labels[which].toString()))
                            .show();
                }
            });
        });
    }

    private void applyScannedIp(SharedPreferences prefs, String ip, String label) {
        ipField.setText(ip);
        prefs.edit().putString("ip", ip).apply();
        status.setText("PC ditemukan: " + label
                + ". Token tetap dari menu HP GadLink, isi sekali lalu Simpan.");
        Toast.makeText(this, "IP PC terisi: " + ip, Toast.LENGTH_SHORT).show();
    }

    private EditText field(String hint) {
        EditText field = new EditText(this);
        field.setHint(hint);
        field.setHintTextColor(Color.parseColor("#64748B"));
        field.setTextColor(Color.WHITE);
        field.setSingleLine(true);
        return field;
    }

    private Button button(String text) {
        Button button = new Button(this);
        button.setText(text);
        button.setTextColor(Color.WHITE);
        button.setBackgroundColor(Color.parseColor("#0F766E"));
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        params.setMargins(4, 8, 4, 8);
        button.setLayoutParams(params);
        return button;
    }

    private void post(String path, String body) {
        String rawIp = ipField.getText().toString().trim();
        if (rawIp.startsWith("http://")) rawIp = rawIp.substring(7);
        if (rawIp.contains(":")) rawIp = rawIp.substring(0, rawIp.indexOf(':'));
        if (rawIp.contains("/")) rawIp = rawIp.substring(0, rawIp.indexOf('/'));
        final String ip = rawIp;
        String token = tokenField.getText().toString().trim();
        if (ip.isEmpty() || token.isEmpty()) {
            runOnUiThread(() -> status.setText("IP PC dan token belum diisi."));
            return;
        }
        net.execute(() -> {
            try {
                String sep = path.contains("?") ? "&" : "?";
                URL url = new URL("http://" + ip + ":47823" + path + sep + "t=" + token);
                HttpURLConnection conn = (HttpURLConnection) url.openConnection();
                conn.setRequestMethod("POST");
                conn.setConnectTimeout(3000);
                conn.setReadTimeout(3000);
                conn.setDoOutput(true);
                byte[] payload = body.getBytes(StandardCharsets.UTF_8);
                // Fixed length, not chunked: server touchpad membaca
                // Content-Length, body chunked bikin teks kosong.
                conn.setFixedLengthStreamingMode(payload.length);
                try (OutputStream out = conn.getOutputStream()) {
                    out.write(payload);
                }
                int code = conn.getResponseCode();
                if (code != 200) {
                    runOnUiThread(() -> status.setText(
                            "Gagal (" + code + "). Cek token dan touchpad GadLink sudah nyala."));
                }
                conn.disconnect();
            } catch (Exception e) {
                runOnUiThread(() -> status.setText(
                        "Tidak sampai ke PC. Cek satu WiFi, IP benar, touchpad GadLink nyala."));
            }
        });
    }

    private class PadListener implements View.OnTouchListener {
        private float lastX;
        private float lastY;
        private long downAt;
        private float moved;

        @Override
        public boolean onTouch(View view, MotionEvent event) {
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    lastX = event.getX();
                    lastY = event.getY();
                    downAt = System.currentTimeMillis();
                    moved = 0;
                    return true;
                case MotionEvent.ACTION_MOVE:
                    float x = event.getX();
                    float y = event.getY();
                    if (event.getPointerCount() >= 2) {
                        int d = Math.round((y - lastY) * 3);
                        if (d != 0) post("/scroll?d=" + d, "");
                    } else {
                        int dx = Math.round((x - lastX) * 2.2f);
                        int dy = Math.round((y - lastY) * 2.2f);
                        moved += Math.abs(dx) + Math.abs(dy);
                        if (dx != 0 || dy != 0) post("/move?dx=" + dx + "&dy=" + dy, "");
                    }
                    lastX = x;
                    lastY = y;
                    return true;
                case MotionEvent.ACTION_UP:
                    long dt = System.currentTimeMillis() - downAt;
                    if (moved < 8 && dt < 300) post("/click?b=0", "");
                    else if (moved < 8 && dt >= 600) post("/click?b=1", "");
                    return true;
                default:
                    return false;
            }
        }
    }
}
