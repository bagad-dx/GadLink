package com.gadlink.touchpad;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.StateListDrawable;
import android.os.Build;
import android.os.Bundle;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** GadLink Touchpad: HP mengendalikan PC lewat server touchpad GadLink. */
public class MainActivity extends Activity {
    // UI v2 simpel modern, palet terang/gelap. Nilai diisi applyPalette()
    // dari pilihan Terang/Gelap/Ikuti HP sebelum UI dibangun.
    private static int BG;
    private static int CARD;
    private static int INK;
    private static int MUTED;
    private static int FAINT;
    private static int TEAL;
    private static int TEAL_DARK;
    private static int TEAL_SOFT;
    private static int GREEN;
    private static int RED;
    private static boolean darkTheme;

    private void applyPalette(SharedPreferences prefs) {
        String mode = prefs.getString("theme_mode", "system");
        int night = getResources().getConfiguration().uiMode
                & android.content.res.Configuration.UI_MODE_NIGHT_MASK;
        darkTheme = "dark".equals(mode)
                || ("system".equals(mode)
                    && night == android.content.res.Configuration.UI_MODE_NIGHT_YES);
        if (darkTheme) {
            BG = Color.rgb(18, 20, 19);
            CARD = Color.rgb(30, 34, 32);
            INK = Color.rgb(237, 242, 240);
            MUTED = Color.rgb(154, 168, 163);
            FAINT = Color.rgb(52, 60, 57);
            TEAL = Color.rgb(45, 212, 191);
            TEAL_DARK = Color.rgb(13, 148, 136);
            TEAL_SOFT = Color.rgb(19, 55, 50);
            GREEN = Color.rgb(34, 197, 94);
            RED = Color.rgb(248, 113, 113);
        } else {
            BG = Color.rgb(246, 248, 247);
            CARD = Color.WHITE;
            INK = Color.rgb(18, 32, 29);
            MUTED = Color.rgb(110, 124, 120);
            FAINT = Color.rgb(226, 232, 230);
            TEAL = Color.rgb(13, 118, 110);
            TEAL_DARK = Color.rgb(10, 95, 89);
            TEAL_SOFT = Color.rgb(224, 242, 240);
            GREEN = Color.rgb(34, 197, 94);
            RED = Color.rgb(220, 38, 38);
        }
    }

    private static final int CONN_OFF = 0;
    private static final int CONN_ON = 1;
    private static final int CONN_BUSY = 2;

    private final ExecutorService net = Executors.newSingleThreadExecutor();
    private EditText ipField;
    private EditText tokenField;
    private EditText textField;
    private TextView status;
    private TextView statusText;
    private TextView targetText;
    private View statusDot;
    private ProgressBar scanProgress;
    private Button scanButton;
    private int connState = CONN_OFF;
    private String lastHeader = "";
    private String lastMessage = "";
    private boolean suppressType;
    private boolean tokenVisible;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        final SharedPreferences prefs = getSharedPreferences("gadlink", MODE_PRIVATE);
        applyPalette(prefs);

        getWindow().setStatusBarColor(BG);
        getWindow().setNavigationBarColor(BG);
        if (Build.VERSION.SDK_INT >= 23 && !darkTheme) {
            getWindow().getDecorView().setSystemUiVisibility(
                    View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR);
        }

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(BG);
        root.setPadding(dp(18), dp(14), dp(18), dp(12));

        // Header: logo + GadLink + titik status + teks status.
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.HORIZONTAL);
        header.setGravity(Gravity.CENTER_VERTICAL);
        ImageView logo = new ImageView(this);
        int logoId = getResources().getIdentifier(
                "ic_launcher", "mipmap", getPackageName());
        if (logoId != 0) {
            logo.setImageResource(logoId);
        } else {
            logo.setBackground(rounded(TEAL, 12, 0, 0));
        }
        logo.setLayoutParams(new LinearLayout.LayoutParams(dp(40), dp(40)));
        header.addView(logo);
        TextView title = new TextView(this);
        title.setText("GadLink");
        title.setTextColor(INK);
        title.setTextSize(22);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        LinearLayout.LayoutParams titleParams = new LinearLayout.LayoutParams(
                0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        titleParams.setMargins(dp(10), 0, 0, 0);
        title.setLayoutParams(titleParams);
        header.addView(title);
        statusDot = new View(this);
        statusDot.setBackground(oval(RED));
        statusDot.setLayoutParams(new LinearLayout.LayoutParams(dp(10), dp(10)));
        header.addView(statusDot);
        statusText = new TextView(this);
        statusText.setText("Belum tersambung");
        statusText.setTextColor(MUTED);
        statusText.setTextSize(13);
        LinearLayout.LayoutParams statusTextParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        statusTextParams.setMargins(dp(6), 0, 0, 0);
        statusText.setLayoutParams(statusTextParams);
        header.addView(statusText);
        root.addView(header);

        // Baris PC tujuan.
        targetText = new TextView(this);
        targetText.setTextColor(MUTED);
        targetText.setTextSize(13);
        LinearLayout.LayoutParams targetParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        targetParams.setMargins(0, dp(8), 0, 0);
        targetText.setLayoutParams(targetParams);
        root.addView(targetText);

        // Kartu koneksi: IP + token rapi, Scan menonjol, pesan status.
        LinearLayout connCard = card();
        LinearLayout.LayoutParams connParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        connParams.setMargins(0, dp(10), 0, 0);
        connCard.setLayoutParams(connParams);

        LinearLayout labels = new LinearLayout(this);
        labels.setOrientation(LinearLayout.HORIZONTAL);
        TextView ipLabel = label("IP PC");
        ipLabel.setLayoutParams(new LinearLayout.LayoutParams(
                0, LinearLayout.LayoutParams.WRAP_CONTENT, 1.1f));
        labels.addView(ipLabel);
        TextView tokenLabel = label("Token · otomatis dari scan");
        LinearLayout.LayoutParams tokenLabelParams = new LinearLayout.LayoutParams(
                0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        tokenLabelParams.setMargins(dp(8), 0, 0, 0);
        tokenLabel.setLayoutParams(tokenLabelParams);
        labels.addView(tokenLabel);
        connCard.addView(labels);

        LinearLayout fields = new LinearLayout(this);
        fields.setOrientation(LinearLayout.HORIZONTAL);
        LinearLayout.LayoutParams fieldsParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        fieldsParams.setMargins(0, dp(6), 0, 0);
        fields.setLayoutParams(fieldsParams);
        ipField = field("192.168.100.10");
        ipField.setInputType(android.text.InputType.TYPE_CLASS_TEXT
                | android.text.InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        ipField.setText(prefs.getString("ip", ""));
        ipField.setLayoutParams(new LinearLayout.LayoutParams(0, dp(46), 1.1f));
        fields.addView(ipField);
        tokenField = field("Token otomatis");
        tokenField.setInputType(android.text.InputType.TYPE_CLASS_TEXT
                | android.text.InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
                | android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD);
        tokenField.setText(prefs.getString("token", ""));
        LinearLayout.LayoutParams tokenParams =
                new LinearLayout.LayoutParams(0, dp(46), 1f);
        tokenParams.setMargins(dp(8), 0, 0, 0);
        tokenField.setLayoutParams(tokenParams);
        fields.addView(tokenField);
        Button eye = whiteButton("Lihat");
        LinearLayout.LayoutParams eyeParams =
                new LinearLayout.LayoutParams(dp(64), dp(46));
        eyeParams.setMargins(dp(8), 0, 0, 0);
        eye.setLayoutParams(eyeParams);
        eye.setOnClickListener(v -> {
            tokenVisible = !tokenVisible;
            int cursor = tokenField.getSelectionStart();
            tokenField.setInputType(android.text.InputType.TYPE_CLASS_TEXT
                    | android.text.InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
                    | (tokenVisible
                        ? android.text.InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
                        : android.text.InputType.TYPE_TEXT_VARIATION_PASSWORD));
            eye.setText(tokenVisible ? "Sembunyi" : "Lihat");
            if (cursor >= 0) tokenField.setSelection(
                    Math.min(cursor, tokenField.getText().length()));
        });
        fields.addView(eye);
        connCard.addView(fields);

        LinearLayout connButtons = new LinearLayout(this);
        connButtons.setOrientation(LinearLayout.HORIZONTAL);
        LinearLayout.LayoutParams connButtonsParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        connButtonsParams.setMargins(0, dp(10), 0, 0);
        connButtons.setLayoutParams(connButtonsParams);
        scanButton = primaryButton("Scan PC di WiFi");
        scanButton.setLayoutParams(new LinearLayout.LayoutParams(0, dp(50), 1.5f));
        scanButton.setOnClickListener(v -> scanPcs(prefs));
        connButtons.addView(scanButton);
        Button save = whiteButton("Simpan");
        LinearLayout.LayoutParams saveParams =
                new LinearLayout.LayoutParams(0, dp(50), 1f);
        saveParams.setMargins(dp(8), 0, 0, 0);
        save.setLayoutParams(saveParams);
        save.setOnClickListener(v -> {
            String ip = cleanIp(ipField.getText().toString());
            String token = tokenField.getText().toString().trim();
            ipField.setText(ip);
            prefs.edit().putString("ip", ip).putString("token", token)
                    .putString("token_" + ip, token).apply();
            refreshTarget(prefs);
            if (ip.isEmpty() || token.isEmpty()) {
                setConn(CONN_OFF, "Belum tersambung",
                        "IP PC dan token belum lengkap. Tekan Scan PC di "
                                + "WiFi, pilih PC-nya, lalu klik Izinkan di PC "
                                + "itu. Token terisi otomatis.");
                return;
            }
            checkConnection(ip, token,
                    "Tersambung ke " + ip + ". Geser di area touchpad untuk "
                            + "menggerakkan kursor PC.");
        });
        connButtons.addView(save);
        connCard.addView(connButtons);

        LinearLayout messageRow = new LinearLayout(this);
        messageRow.setOrientation(LinearLayout.HORIZONTAL);
        messageRow.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams messageParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        messageParams.setMargins(0, dp(10), 0, 0);
        messageRow.setLayoutParams(messageParams);
        scanProgress = new ProgressBar(this);
        scanProgress.setIndeterminate(true);
        if (Build.VERSION.SDK_INT >= 21) {
            scanProgress.setIndeterminateTintList(
                    android.content.res.ColorStateList.valueOf(TEAL));
        }
        scanProgress.setVisibility(View.GONE);
        scanProgress.setLayoutParams(new LinearLayout.LayoutParams(dp(18), dp(18)));
        messageRow.addView(scanProgress);
        status = new TextView(this);
        status.setTextColor(MUTED);
        status.setTextSize(12.5f);
        status.setMaxLines(2);
        status.setEllipsize(android.text.TextUtils.TruncateAt.END);
        status.setMinHeight(dp(18));
        LinearLayout.LayoutParams statusParams = new LinearLayout.LayoutParams(
                0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
        statusParams.setMargins(dp(8), 0, 0, 0);
        status.setLayoutParams(statusParams);
        messageRow.addView(status);
        connCard.addView(messageRow);
        root.addView(connCard);

        // Area touchpad: kartu putih besar bersih.
        LinearLayout pad = new LinearLayout(this);
        pad.setOrientation(LinearLayout.VERTICAL);
        pad.setGravity(Gravity.CENTER);
        pad.setBackground(rounded(CARD, 24, FAINT, 1));
        LinearLayout.LayoutParams padParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f);
        padParams.setMargins(0, dp(14), 0, 0);
        pad.setLayoutParams(padParams);
        TextView padHint = padText("Geser untuk menggerakkan kursor", 16, MUTED);
        pad.addView(padHint);
        TextView padHint2 = padText("Ketuk klik kiri · tahan klik kanan", 13.5f, MUTED);
        LinearLayout.LayoutParams hint2Params = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        hint2Params.setMargins(0, dp(6), 0, 0);
        padHint2.setLayoutParams(hint2Params);
        pad.addView(padHint2);
        TextView padHint3 = padText("Dua jari geser = scroll", 12.5f, MUTED);
        LinearLayout.LayoutParams hint3Params = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        hint3Params.setMargins(0, dp(4), 0, 0);
        padHint3.setLayoutParams(hint3Params);
        pad.addView(padHint3);
        pad.setOnTouchListener(new PadListener());
        root.addView(pad);

        // Grid klik/scroll: putih, sama tinggi, weight agar tidak tumpang tindih.
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        LinearLayout.LayoutParams rowParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        rowParams.setMargins(0, dp(12), 0, 0);
        row.setLayoutParams(rowParams);
        Button left = whiteButton("Klik kiri");
        left.setOnClickListener(v -> post("/click?b=0", ""));
        Button right = whiteButton("Klik kanan");
        right.setOnClickListener(v -> post("/click?b=1", ""));
        Button up = whiteButton("Scroll atas");
        up.setOnClickListener(v -> post("/scroll?d=240", ""));
        Button down = whiteButton("Scroll bawah");
        down.setOnClickListener(v -> post("/scroll?d=-240", ""));
        Button[] grid = new Button[]{left, right, up, down};
        for (int i = 0; i < grid.length; i++) {
            LinearLayout.LayoutParams p =
                    new LinearLayout.LayoutParams(0, dp(54), 1f);
            if (i > 0) p.setMargins(dp(8), 0, 0, 0);
            grid[i].setLayoutParams(p);
            row.addView(grid[i]);
        }
        root.addView(row);

        // Kartu ketik: kolom + catatan + Enter/Hapus.
        LinearLayout typeCard = card();
        LinearLayout.LayoutParams typeParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        typeParams.setMargins(0, dp(12), 0, 0);
        typeCard.setLayoutParams(typeParams);
        textField = new EditText(this);
        textField.setHint("Ketik untuk PC");
        textField.setHintTextColor(MUTED);
        textField.setTextColor(INK);
        textField.setTextSize(15);
        textField.setSingleLine(true);
        textField.setBackgroundColor(Color.TRANSPARENT);
        textField.setPadding(0, dp(4), 0, dp(10));
        textField.setLayoutParams(new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT));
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
                if (suppressType) return;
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
        typeCard.addView(textField);
        View divider = new View(this);
        divider.setBackgroundColor(FAINT);
        divider.setLayoutParams(new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(1)));
        typeCard.addView(divider);
        LinearLayout typeRow = new LinearLayout(this);
        typeRow.setOrientation(LinearLayout.HORIZONTAL);
        typeRow.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout.LayoutParams typeRowParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        typeRowParams.setMargins(0, dp(10), 0, 0);
        typeRow.setLayoutParams(typeRowParams);
        TextView typeNote = new TextView(this);
        typeNote.setText("Langsung terkirim per huruf");
        typeNote.setTextColor(MUTED);
        typeNote.setTextSize(12.5f);
        typeNote.setMaxLines(2);
        typeNote.setEllipsize(android.text.TextUtils.TruncateAt.END);
        typeNote.setLayoutParams(new LinearLayout.LayoutParams(
                0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f));
        typeRow.addView(typeNote);
        Button clear = whiteButton("Bersihkan");
        clear.setTextSize(12.5f);
        clear.setTextColor(TEAL);
        clear.setLayoutParams(new LinearLayout.LayoutParams(dp(76), dp(40)));
        clear.setOnClickListener(v -> {
            // Text already sent per character; just clear the field
            // without triggering backspaces.
            suppressType = true;
            textField.setText("");
            suppressType = false;
        });
        typeRow.addView(clear);
        Button enter = whiteButton("Enter");
        LinearLayout.LayoutParams enterParams =
                new LinearLayout.LayoutParams(dp(64), dp(40));
        enterParams.setMargins(dp(8), 0, 0, 0);
        enter.setLayoutParams(enterParams);
        enter.setOnClickListener(v -> post("/key?vk=13", ""));
        typeRow.addView(enter);
        Button del = whiteButton("Hapus");
        LinearLayout.LayoutParams delParams =
                new LinearLayout.LayoutParams(dp(64), dp(40));
        delParams.setMargins(dp(8), 0, 0, 0);
        del.setLayoutParams(delParams);
        del.setOnClickListener(v -> post("/key?vk=8", ""));
        typeRow.addView(del);
        typeCard.addView(typeRow);
        root.addView(typeCard);

        // Unduh file + catatan WiFi lokal.
        Button download = primaryButton("Unduh file dari PC");
        LinearLayout.LayoutParams downloadParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(50));
        downloadParams.setMargins(0, dp(12), 0, 0);
        download.setLayoutParams(downloadParams);
        download.setOnClickListener(v -> {
            String ip = cleanIp(ipField.getText().toString());
            String token = tokenField.getText().toString().trim();
            if (ip.isEmpty() || token.isEmpty()) {
                setConn(CONN_OFF, "Belum tersambung",
                        "Isi IP dan token dulu, lalu Simpan.");
                return;
            }
            String url = "http://" + ip + ":47823/download?t=" + token;
            startActivity(new android.content.Intent(
                    android.content.Intent.ACTION_VIEW, android.net.Uri.parse(url)));
        });
        root.addView(download);
        // Pilihan tema: Terang / Gelap / Ikuti HP.
        LinearLayout themeRow = new LinearLayout(this);
        themeRow.setOrientation(LinearLayout.HORIZONTAL);
        LinearLayout.LayoutParams themeRowParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, dp(42));
        themeRowParams.setMargins(0, dp(12), 0, 0);
        themeRow.setLayoutParams(themeRowParams);
        String[][] themeOptions = {
                {"light", "Terang"}, {"dark", "Gelap"}, {"system", "Ikuti HP"}};
        String currentMode = prefs.getString("theme_mode", "system");
        for (int i = 0; i < themeOptions.length; i++) {
            final String mode = themeOptions[i][0];
            boolean selected = mode.equals(currentMode);
            Button themeButton = selected
                    ? primaryButton(themeOptions[i][1])
                    : whiteButton(themeOptions[i][1]);
            themeButton.setTextSize(13);
            LinearLayout.LayoutParams themeParams =
                    new LinearLayout.LayoutParams(0, dp(42), 1f);
            if (i > 0) themeParams.setMargins(dp(8), 0, 0, 0);
            themeButton.setLayoutParams(themeParams);
            themeButton.setOnClickListener(v -> {
                prefs.edit().putString("theme_mode", mode).apply();
                recreate();
            });
            themeRow.addView(themeButton);
        }
        root.addView(themeRow);

        TextView footer = new TextView(this);
        footer.setText("WiFi lokal · tanpa kuota");
        footer.setTextColor(MUTED);
        footer.setTextSize(12);
        footer.setGravity(Gravity.CENTER);
        LinearLayout.LayoutParams footerParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        footerParams.setMargins(0, dp(10), 0, 0);
        footer.setLayoutParams(footerParams);
        root.addView(footer);

        setContentView(root);

        refreshTarget(prefs);
        String savedIp = cleanIp(prefs.getString("ip", ""));
        String savedToken = prefs.getString("token", "").trim();
        if (!savedIp.isEmpty() && !savedToken.isEmpty()) {
            checkConnection(savedIp, savedToken,
                    "Tersambung ke " + savedIp + ". Geser di area touchpad "
                            + "untuk menggerakkan kursor PC.");
        } else {
            setConn(CONN_OFF, "Belum tersambung",
                    "Tekan Scan PC di WiFi, pilih PC-nya, lalu klik "
                            + "Izinkan di PC itu. Token terisi otomatis.");
        }
    }

    private int dp(float value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private GradientDrawable rounded(int fill, float radiusDp,
                                     int strokeColor, int strokeDp) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setShape(GradientDrawable.RECTANGLE);
        drawable.setColor(fill);
        drawable.setCornerRadius(dp(radiusDp));
        if (strokeDp > 0) drawable.setStroke(dp(strokeDp), strokeColor);
        return drawable;
    }

    private GradientDrawable oval(int fill) {
        GradientDrawable drawable = new GradientDrawable();
        drawable.setShape(GradientDrawable.OVAL);
        drawable.setColor(fill);
        return drawable;
    }

    private StateListDrawable buttonBackground(boolean primary) {
        StateListDrawable states = new StateListDrawable();
        if (primary) {
            states.addState(new int[]{android.R.attr.state_pressed},
                    rounded(TEAL_DARK, 16, 0, 0));
            states.addState(new int[]{-android.R.attr.state_enabled},
                    rounded(darkTheme ? FAINT : Color.rgb(148, 184, 179), 16, 0, 0));
            states.addState(new int[]{},
                    rounded(darkTheme ? TEAL_DARK : TEAL, 16, 0, 0));
        } else {
            states.addState(new int[]{android.R.attr.state_pressed},
                    rounded(TEAL_SOFT, 16, FAINT, 1));
            states.addState(new int[]{}, rounded(CARD, 16, FAINT, 1));
        }
        return states;
    }

    private LinearLayout card() {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(rounded(CARD, 20, FAINT, 1));
        card.setPadding(dp(14), dp(12), dp(14), dp(12));
        return card;
    }

    private TextView label(String text) {
        TextView label = new TextView(this);
        label.setText(text);
        label.setTextColor(MUTED);
        label.setTextSize(12);
        label.setTypeface(Typeface.DEFAULT_BOLD);
        return label;
    }

    private TextView padText(String text, float size, int color) {
        TextView view = new TextView(this);
        view.setText(text);
        view.setTextColor(color);
        view.setTextSize(size);
        view.setGravity(Gravity.CENTER);
        view.setClickable(false);
        view.setFocusable(false);
        return view;
    }

    private EditText field(String hint) {
        EditText field = new EditText(this);
        field.setHint(hint);
        field.setHintTextColor(MUTED);
        field.setTextColor(INK);
        field.setTextSize(14);
        field.setSingleLine(true);
        field.setBackground(rounded(BG, 12, FAINT, 1));
        field.setPadding(dp(12), 0, dp(12), 0);
        return field;
    }

    private Button baseButton(String text, boolean primary) {
        Button button = new Button(this);
        button.setText(text);
        button.setAllCaps(false);
        button.setTextSize(primary ? 15 : 13.5f);
        button.setTextColor(primary ? Color.WHITE : INK);
        if (primary) button.setTypeface(Typeface.DEFAULT_BOLD);
        button.setBackground(buttonBackground(primary));
        button.setPadding(dp(6), 0, dp(6), 0);
        button.setMaxLines(2);
        button.setGravity(Gravity.CENTER);
        return button;
    }

    private Button primaryButton(String text) {
        return baseButton(text, true);
    }

    private Button whiteButton(String text) {
        return baseButton(text, false);
    }

    private String cleanIp(String raw) {
        String ip = raw == null ? "" : raw.trim();
        if (ip.startsWith("http://")) ip = ip.substring(7);
        if (ip.startsWith("https://")) ip = ip.substring(8);
        if (ip.contains(":")) ip = ip.substring(0, ip.indexOf(':'));
        if (ip.contains("/")) ip = ip.substring(0, ip.indexOf('/'));
        return ip.trim();
    }

    private void refreshTarget(SharedPreferences prefs) {
        String ip = cleanIp(ipField.getText().toString());
        String name = prefs.getString("pc_name", "");
        if (ip.isEmpty()) {
            targetText.setText("Belum ada PC tujuan");
        } else if (!name.isEmpty() && ip.equals(cleanIp(prefs.getString("ip", "")))) {
            targetText.setText(name + " · " + ip);
        } else {
            targetText.setText("PC · " + ip);
        }
    }

    /** Header dot + teks + pesan; message null = pesan lama dipertahankan. */
    private void setConn(int state, String header, String message) {
        if (state == connState && header.equals(lastHeader)
                && (message == null || message.equals(lastMessage))) {
            return;
        }
        connState = state;
        lastHeader = header;
        statusDot.setBackground(oval(
                state == CONN_ON ? GREEN : state == CONN_BUSY ? TEAL : RED));
        statusText.setText(header);
        statusText.setTextColor(state == CONN_ON ? INK : MUTED);
        if (message != null) {
            lastMessage = message;
            status.setText(message);
        }
    }

    /** Cek hidup ke PC (gerak 0,0 tidak mengubah kursor) sesudah Simpan/scan. */
    private void checkConnection(final String ip, final String token,
                                 final String successMessage) {
        setConn(CONN_BUSY, "Menyambungkan...", "Menyambungkan ke " + ip + "...");
        net.execute(() -> {
            try {
                URL url = new URL("http://" + ip
                        + ":47823/move?dx=0&dy=0&t=" + token);
                HttpURLConnection conn = (HttpURLConnection) url.openConnection();
                conn.setRequestMethod("POST");
                conn.setConnectTimeout(3000);
                conn.setReadTimeout(3000);
                conn.setDoOutput(true);
                conn.setFixedLengthStreamingMode(0);
                try (OutputStream out = conn.getOutputStream()) {
                    out.write(new byte[0]);
                }
                int code = conn.getResponseCode();
                conn.disconnect();
                if (code == 200) {
                    runOnUiThread(() ->
                            setConn(CONN_ON, "Tersambung", successMessage));
                } else {
                    runOnUiThread(() -> setConn(CONN_OFF, "Gagal tersambung",
                            "Gagal (" + code + "). Token untuk PC ini "
                                    + "tidak cocok. Tekan Scan PC di WiFi, "
                                    + "pilih PC-nya, klik Izinkan di PC itu."));
                }
            } catch (Exception e) {
                runOnUiThread(() -> setConn(CONN_OFF, "Tidak tersambung",
                        "Tidak sampai ke PC " + ip + ". Cek satu WiFi, IP "
                                + "benar, touchpad GadLink nyala."));
            }
        });
    }

    // Broadcast GADLINK_SCAN on UDP 47824; every GadLink PC with its
    // touchpad on replies with name|LAN IP|port (never the token).
    // One PC found: fill the IP right away. Several: pick from a list.
    private void scanPcs(final SharedPreferences prefs) {
        scanButton.setEnabled(false);
        scanButton.setText("Mencari PC di WiFi ini...");
        scanProgress.setVisibility(View.VISIBLE);
        setConn(CONN_BUSY, "Mencari PC...",
                "Mencari PC di WiFi ini... Tunggu sebentar, sekitar 3 detik.");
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
                        found.put(ip, parts[1]);
                    }
                }
            } catch (Exception e) {
                runOnUiThread(() -> {
                    finishScanUi();
                    setConn(CONN_OFF, "Scan gagal",
                            "Scan gagal. Pastikan HP dan PC satu WiFi.");
                });
                return;
            }
            runOnUiThread(() -> {
                finishScanUi();
                if (found.isEmpty()) {
                    setConn(CONN_OFF, "PC tidak ditemukan",
                            "PC tidak ditemukan. Pastikan GadLink di PC nyala, "
                                    + "touchpad-nya aktif, dan HP-PC satu WiFi.");
                } else if (found.size() == 1) {
                    String ip = found.keySet().iterator().next();
                    applyScannedIp(prefs, ip, found.get(ip));
                } else {
                    showPcPicker(prefs, found);
                }
            });
        });
    }

    private void finishScanUi() {
        scanButton.setEnabled(true);
        scanButton.setText("Scan PC di WiFi");
        scanProgress.setVisibility(View.GONE);
    }

    private void showPcPicker(final SharedPreferences prefs,
                              LinkedHashMap<String, String> found) {
        setConn(CONN_BUSY, "PC ditemukan",
                "PC ditemukan. Tap PC yang mau dikendalikan.");
        LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        list.setBackgroundColor(BG);
        list.setPadding(dp(18), dp(14), dp(18), dp(6));
        TextView subtitle = new TextView(this);
        subtitle.setText("Tap PC yang mau dikendalikan.");
        subtitle.setTextColor(MUTED);
        subtitle.setTextSize(13.5f);
        list.addView(subtitle);
        final AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle("PC ditemukan")
                .setNegativeButton("Batal", (d, which) ->
                        setConn(CONN_OFF, "Belum tersambung",
                                "Pemilihan PC dibatalkan. Tekan Scan PC di "
                                        + "WiFi untuk mencari lagi."))
                .create();
        for (final String ip : found.keySet()) {
            final String name = found.get(ip);
            LinearLayout rowView = new LinearLayout(this);
            rowView.setOrientation(LinearLayout.HORIZONTAL);
            rowView.setGravity(Gravity.CENTER_VERTICAL);
            rowView.setBackground(rounded(CARD, 16, FAINT, 1));
            rowView.setPadding(dp(14), dp(12), dp(14), dp(12));
            LinearLayout.LayoutParams rowParams = new LinearLayout.LayoutParams(
                    LinearLayout.LayoutParams.MATCH_PARENT,
                    LinearLayout.LayoutParams.WRAP_CONTENT);
            rowParams.setMargins(0, dp(10), 0, 0);
            rowView.setLayoutParams(rowParams);
            TextView icon = new TextView(this);
            icon.setText("PC");
            icon.setTextColor(TEAL);
            icon.setTextSize(13);
            icon.setTypeface(Typeface.DEFAULT_BOLD);
            icon.setGravity(Gravity.CENTER);
            icon.setBackground(rounded(TEAL_SOFT, 12, 0, 0));
            icon.setLayoutParams(new LinearLayout.LayoutParams(dp(48), dp(48)));
            rowView.addView(icon);
            LinearLayout texts = new LinearLayout(this);
            texts.setOrientation(LinearLayout.VERTICAL);
            LinearLayout.LayoutParams textsParams = new LinearLayout.LayoutParams(
                    0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f);
            textsParams.setMargins(dp(12), 0, 0, 0);
            texts.setLayoutParams(textsParams);
            TextView nameView = new TextView(this);
            nameView.setText(name);
            nameView.setTextColor(INK);
            nameView.setTextSize(16);
            nameView.setTypeface(Typeface.DEFAULT_BOLD);
            nameView.setSingleLine(true);
            nameView.setEllipsize(android.text.TextUtils.TruncateAt.END);
            texts.addView(nameView);
            TextView ipView = new TextView(this);
            ipView.setText("PC · " + ip);
            ipView.setTextColor(MUTED);
            ipView.setTextSize(13);
            texts.addView(ipView);
            rowView.addView(texts);
            View dot = new View(this);
            dot.setBackground(oval(GREEN));
            dot.setLayoutParams(new LinearLayout.LayoutParams(dp(10), dp(10)));
            rowView.addView(dot);
            TextView chevron = new TextView(this);
            chevron.setText("›");
            chevron.setTextColor(MUTED);
            chevron.setTextSize(20);
            LinearLayout.LayoutParams chevronParams = new LinearLayout.LayoutParams(
                    LinearLayout.LayoutParams.WRAP_CONTENT,
                    LinearLayout.LayoutParams.WRAP_CONTENT);
            chevronParams.setMargins(dp(6), 0, 0, 0);
            chevron.setLayoutParams(chevronParams);
            rowView.addView(chevron);
            rowView.setOnClickListener(v -> {
                dialog.dismiss();
                applyScannedIp(prefs, ip, name);
            });
            list.addView(rowView);
        }
        TextView note = new TextView(this);
        note.setText("Tap PC-nya, lalu klik Izinkan di PC itu. Token "
                + "terisi otomatis dan tersimpan per PC.");
        note.setTextColor(MUTED);
        note.setTextSize(12.5f);
        LinearLayout.LayoutParams noteParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        noteParams.setMargins(0, dp(14), 0, dp(8));
        note.setLayoutParams(noteParams);
        list.addView(note);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(list);
        dialog.setView(scroll);
        dialog.show();
    }

    private void applyScannedIp(SharedPreferences prefs, String ip, String name) {
        ipField.setText(ip);
        String saved = prefs.getString("token_" + ip, "").trim();
        // Migrasi token lama: hanya dipakai kalau IP tersimpan memang IP ini.
        if (saved.isEmpty() && ip.equals(cleanIp(prefs.getString("ip", "")))) {
            saved = prefs.getString("token", "").trim();
        }
        prefs.edit().putString("ip", ip).putString("pc_name", name).apply();
        refreshTarget(prefs);
        if (!saved.isEmpty()) {
            tokenField.setText(saved);
            prefs.edit().putString("token", saved)
                    .putString("token_" + ip, saved).apply();
            checkConnection(ip, saved,
                    "Tersambung ke " + name + " (" + ip + "). Geser di area "
                            + "touchpad untuk menggerakkan kursor PC.");
        } else {
            tokenField.setText("");
            requestPairing(prefs, ip, name);
        }
    }

    // Minta izin ke PC terpilih: popup Izinkan/Tolak muncul di PC itu.
    // Token TIDAK pernah datang dari broadcast scan; hanya dari balasan
    // permintaan ini sesudah user mengizinkan di PC.
    private void requestPairing(final SharedPreferences prefs,
                                final String ip, final String name) {
        setConn(CONN_BUSY, "Menunggu izin...",
                "Menunggu izin di " + name + ". Klik Izinkan di popup "
                        + "GadLink pada PC itu.");
        scanProgress.setVisibility(View.VISIBLE);
        net.execute(() -> {
            try {
                String phone = Build.MODEL == null ? "HP" : Build.MODEL;
                URL url = new URL("http://" + ip + ":47823/pair-request?name="
                        + java.net.URLEncoder.encode(phone, "UTF-8"));
                HttpURLConnection conn = (HttpURLConnection) url.openConnection();
                conn.setRequestMethod("POST");
                conn.setConnectTimeout(5000);
                conn.setReadTimeout(70000);
                conn.setDoOutput(true);
                conn.setFixedLengthStreamingMode(0);
                try (OutputStream out = conn.getOutputStream()) {
                    out.write(new byte[0]);
                }
                int code = conn.getResponseCode();
                StringBuilder body = new StringBuilder();
                java.io.InputStream stream = code == 200
                        ? conn.getInputStream() : conn.getErrorStream();
                if (stream != null) {
                    try (BufferedReader reader = new BufferedReader(
                            new InputStreamReader(stream, StandardCharsets.UTF_8))) {
                        String line;
                        while ((line = reader.readLine()) != null) body.append(line);
                    }
                }
                conn.disconnect();
                String token = body.toString().trim();
                runOnUiThread(() -> {
                    scanProgress.setVisibility(View.GONE);
                    if (code == 200 && !token.isEmpty()) {
                        tokenField.setText(token);
                        prefs.edit().putString("ip", ip)
                                .putString("pc_name", name)
                                .putString("token", token)
                                .putString("token_" + ip, token).apply();
                        refreshTarget(prefs);
                        Toast.makeText(this, "Tersambung ke " + name,
                                Toast.LENGTH_SHORT).show();
                        checkConnection(ip, token,
                                "Tersambung ke " + name + " (" + ip + "). "
                                        + "Geser di area touchpad untuk "
                                        + "menggerakkan kursor PC.");
                    } else if (code == 403) {
                        setConn(CONN_OFF, "Ditolak di PC",
                                "Permintaan ditolak di " + name + ". Tekan "
                                        + "Scan lagi dan klik Izinkan di PC itu.");
                    } else if (code == 408) {
                        setConn(CONN_OFF, "Izin kedaluwarsa",
                                "Tidak ada izin di " + name + " dalam 1 menit. "
                                        + "Tekan Scan lagi, lalu klik Izinkan "
                                        + "di PC itu.");
                    } else if (code == 429) {
                        setConn(CONN_OFF, "PC lagi sibuk",
                                name + " lagi menampilkan permintaan izin lain. "
                                        + "Tunggu sebentar, lalu Scan lagi.");
                    } else {
                        setConn(CONN_OFF, "Gagal tersambung",
                                "Gagal (" + code + ") dari " + name + ". "
                                        + "Pastikan GadLink di PC itu versi "
                                        + "terbaru dan touchpad-nya nyala.");
                    }
                });
            } catch (Exception e) {
                runOnUiThread(() -> {
                    scanProgress.setVisibility(View.GONE);
                    setConn(CONN_OFF, "Tidak tersambung",
                            "Tidak sampai ke " + name + " (" + ip + "). Cek "
                                    + "satu WiFi dan GadLink di PC itu nyala, "
                                    + "lalu Scan lagi.");
                });
            }
        });
    }

    private void post(String path, String body) {
        final String ip = cleanIp(ipField.getText().toString());
        String token = tokenField.getText().toString().trim();
        if (ip.isEmpty() || token.isEmpty()) {
            runOnUiThread(() -> setConn(CONN_OFF, "Belum tersambung",
                    "IP PC dan token belum diisi. Scan PC di WiFi atau isi "
                            + "manual, lalu Simpan."));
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
                conn.disconnect();
                if (code == 200) {
                    runOnUiThread(() -> setConn(CONN_ON, "Tersambung", null));
                } else {
                    runOnUiThread(() -> setConn(CONN_OFF, "Gagal tersambung",
                            "Gagal (" + code + "). Token untuk PC ini "
                                    + "tidak cocok. Tekan Scan PC di WiFi, "
                                    + "pilih PC-nya, klik Izinkan di PC itu."));
                }
            } catch (Exception e) {
                runOnUiThread(() -> setConn(CONN_OFF, "Tidak tersambung",
                        "Tidak sampai ke PC. Cek satu WiFi, IP benar, "
                                + "touchpad GadLink nyala."));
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
