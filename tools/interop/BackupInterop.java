import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.SecureRandom;
import java.util.zip.*;
import javax.crypto.*;
import javax.crypto.spec.*;

/**
 * Checks that .browsepocket files cross between the Android and Windows apps. It uses exactly the
 * JCE calls of Android's Backups.kt (PBKDF2WithHmacSHA256, 210,000 rounds; AES/GCM/NoPadding through
 * CipherOutputStream and CipherInputStream), with JSON shaped like kotlinx.serialization's output.
 *
 *   java BackupInterop.java write <file> <password>   writes an Android-style encrypted backup
 *   java BackupInterop.java read  <file> <password>   decrypts any backup and prints its JSON entries
 */
public class BackupInterop {
    static final String MAGIC = "BPK1";

    public static void main(String[] args) throws Exception {
        if (args.length != 3) throw new IllegalArgumentException("usage: write|read <file> <password>");
        if (args[0].equals("write")) write(Path.of(args[1]), args[2]);
        else read(Path.of(args[1]), args[2]);
    }

    static Cipher cipher(String password, byte[] salt, byte[] iv, int mode) throws Exception {
        PBEKeySpec spec = new PBEKeySpec(password.toCharArray(), salt, 210_000, 256);
        SecretKeySpec key = new SecretKeySpec(SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256").generateSecret(spec).getEncoded(), "AES");
        spec.clearPassword();
        Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
        c.init(mode, key, new GCMParameterSpec(128, iv));
        return c;
    }

    static void write(Path file, String password) throws Exception {
        String manifest = "{\"app\":\"BrowsePocket\",\"schema\":1,\"createdAt\":1763400000000,\"includesHistory\":true,\"includesArchives\":true}";
        String data = "{\"bookmarks\":["
            + "{\"id\":1,\"parentId\":null,\"isFolder\":true,\"title\":\"Pocket apps\",\"url\":null,\"position\":0,\"createdAt\":1763300000000},"
            + "{\"id\":2,\"parentId\":1,\"isFolder\":false,\"title\":\"Søren's \\\"blog\\\" ✨\",\"url\":\"https://example.dk/blog\",\"position\":0,\"createdAt\":1763300000001},"
            + "{\"id\":3,\"parentId\":null,\"isFolder\":false,\"title\":\"Bad\",\"url\":\"javascript:alert(1)\",\"position\":1,\"createdAt\":1763300000002}],"
            + "\"readingList\":[{\"id\":7,\"url\":\"https://news.example/story\",\"title\":\"A story\",\"excerpt\":\"Once\",\"archiveFile\":\"0f8fad5b-d9cb-469f-a165-70867728950e.mht\",\"savedAt\":1763300000003,\"readAt\":null}],"
            + "\"siteSettings\":[{\"origin\":\"https://news.example\",\"javascript\":null,\"cookies3p\":false,\"blocking\":false,\"desktopMode\":true,\"textZoom\":120,\"darkening\":null,\"camera\":null,\"microphone\":null,\"location\":null,\"protectedMedia\":null,\"popups\":null,\"autoplay\":null,\"updatedAt\":1763300000004}],"
            + "\"searchEngines\":[{\"id\":42,\"name\":\"Kagi\",\"searchUrl\":\"https://kagi.com/search?q=%s\",\"suggestUrl\":null,\"isBuiltIn\":false,\"position\":100}],"
            + "\"pinnedSites\":[{\"id\":1,\"url\":\"https://example.com\",\"title\":\"Example\",\"position\":0}],"
            + "\"history\":[{\"id\":5,\"url\":\"https://example.com/\",\"title\":\"Example\",\"visitCount\":4,\"typedCount\":1,\"lastVisit\":1763300000005}],"
            + "\"preferences\":{\"blocking\":{\"type\":\"boolean\",\"value\":\"true\"},\"searchEngineId\":{\"type\":\"long\",\"value\":\"42\"},\"toolbarTop\":{\"type\":\"boolean\",\"value\":\"true\"}}}";

        ByteArrayOutputStream zipBytes = new ByteArrayOutputStream();
        try (ZipOutputStream zip = new ZipOutputStream(zipBytes)) {
            entry(zip, "manifest.json", manifest.getBytes(StandardCharsets.UTF_8));
            entry(zip, "data.json", data.getBytes(StandardCharsets.UTF_8));
            entry(zip, "archives/0f8fad5b-d9cb-469f-a165-70867728950e.mht", "MIME-Version: 1.0\r\nSubject: A story\r\n\r\nhello".getBytes(StandardCharsets.UTF_8));
        }
        try (OutputStream out = Files.newOutputStream(file)) {
            byte[] salt = new byte[16];
            byte[] iv = new byte[12];
            new SecureRandom().nextBytes(salt);
            new SecureRandom().nextBytes(iv);
            out.write(MAGIC.getBytes(StandardCharsets.US_ASCII));
            out.write(salt);
            out.write(iv);
            try (CipherOutputStream sealed = new CipherOutputStream(out, cipher(password, salt, iv, Cipher.ENCRYPT_MODE))) {
                sealed.write(zipBytes.toByteArray());
            }
        }
        System.out.println("wrote " + file);
    }

    static void entry(ZipOutputStream zip, String name, byte[] bytes) throws IOException {
        zip.putNextEntry(new ZipEntry(name));
        zip.write(bytes);
        zip.closeEntry();
    }

    static void read(Path file, String password) throws Exception {
        byte[] all = Files.readAllBytes(file);
        InputStream plain;
        if (all.length >= 4 && new String(all, 0, 4, StandardCharsets.US_ASCII).equals(MAGIC)) {
            byte[] salt = java.util.Arrays.copyOfRange(all, 4, 20);
            byte[] iv = java.util.Arrays.copyOfRange(all, 20, 32);
            InputStream body = new ByteArrayInputStream(all, 32, all.length - 32);
            plain = new CipherInputStream(body, cipher(password, salt, iv, Cipher.DECRYPT_MODE));
        } else {
            plain = new ByteArrayInputStream(all);
        }
        Path temp = Files.createTempFile("interop-", ".zip");
        try {
            try (InputStream in = plain) { Files.copy(in, temp, StandardCopyOption.REPLACE_EXISTING); }
            try (ZipFile zip = new ZipFile(temp.toFile())) {
                zip.stream().forEach(e -> {
                    try (InputStream in = zip.getInputStream(e)) {
                        byte[] bytes = in.readAllBytes();
                        System.out.println("== " + e.getName() + " (" + bytes.length + " bytes)");
                        if (e.getName().endsWith(".json")) System.out.println(new String(bytes, StandardCharsets.UTF_8));
                    } catch (IOException ex) {
                        throw new UncheckedIOException(ex);
                    }
                });
            }
        } finally {
            Files.deleteIfExists(temp);
        }
    }
}
