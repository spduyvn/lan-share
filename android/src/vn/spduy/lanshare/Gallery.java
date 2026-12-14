package vn.spduy.lanshare;

import android.content.ContentUris;
import android.content.Context;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.provider.MediaStore;
import android.util.LruCache;
import android.util.Size;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.*;

import java.util.*;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Lưới ảnh/video lấy từ MediaStore, mới nhất trước. */
class Gallery extends BaseAdapter {
    static class Item {
        long id, size, duration, date;
        boolean video;
        String name;

        /** Ghi nhớ đã gửi: đổi nội dung (kích thước) thì coi là mục mới. */
        String key() {
            return id + ":" + size;
        }

        Uri uri() {
            return ContentUris.withAppendedId(video ? MediaStore.Video.Media.EXTERNAL_CONTENT_URI
                    : MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id);
        }
    }

    static final int ALL = 0, PHOTOS = 1, VIDEOS = 2;

    private final Context context;
    private final ExecutorService loader = Executors.newFixedThreadPool(3);
    private final LruCache<Long, Bitmap> cache =
            new LruCache<Long, Bitmap>((int) (Runtime.getRuntime().maxMemory() / 8)) {
                protected int sizeOf(Long key, Bitmap value) {
                    return value.getByteCount();
                }
            };
    private List<Item> all = new ArrayList<>();
    private final List<Item> shown = new ArrayList<>();
    private final Set<Long> selected = new HashSet<>();
    private Set<Long> beforeDrag;
    private int filter = ALL;

    Gallery(Context context) {
        this.context = context;
    }

    /** Chạy ở luồng nền. */
    static List<Item> query(Context context) {
        List<Item> items = new ArrayList<>();
        String[] columns = {MediaStore.MediaColumns._ID, MediaStore.Files.FileColumns.MEDIA_TYPE,
                MediaStore.MediaColumns.SIZE, MediaStore.MediaColumns.DURATION,
                MediaStore.MediaColumns.DISPLAY_NAME, MediaStore.MediaColumns.DATE_ADDED};
        String where = MediaStore.Files.FileColumns.MEDIA_TYPE + " IN ("
                + MediaStore.Files.FileColumns.MEDIA_TYPE_IMAGE + ","
                + MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO + ")";
        try (Cursor c = context.getContentResolver().query(MediaStore.Files.getContentUri("external"),
                columns, where, null, MediaStore.MediaColumns.DATE_ADDED + " DESC")) {
            while (c != null && c.moveToNext()) {
                Item item = new Item();
                item.id = c.getLong(0);
                item.video = c.getInt(1) == MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO;
                item.size = c.getLong(2);
                item.duration = c.getLong(3);
                item.name = c.getString(4);
                item.date = c.getLong(5);
                items.add(item);
            }
        }
        return items;
    }

    void setItems(List<Item> items) {
        all = items;
        Set<Long> still = new HashSet<>();
        for (Item item : items) still.add(item.id);
        selected.retainAll(still);
        refresh();
    }

    void setFilter(int value) {
        filter = value;
        refresh();
    }

    private void refresh() {
        shown.clear();
        for (Item item : all)
            if (filter == ALL || (filter == VIDEOS) == item.video) shown.add(item);
        notifyDataSetChanged();
    }

    void toggle(int position) {
        long id = shown.get(position).id;
        if (!selected.remove(id)) selected.add(id);
        notifyDataSetChanged();
    }

    /** Bắt đầu kéo từ một ảnh; trả về true nếu lần kéo này là chọn, false nếu là bỏ chọn. */
    boolean beginDrag(int position) {
        beforeDrag = new HashSet<>(selected);
        return !selected.contains(shown.get(position).id);
    }

    /** Áp dụng cho dải từ ảnh bắt đầu tới ảnh đang chạm; kéo ngược lại thì phần thừa trở về như cũ. */
    void dragTo(int from, int to, boolean select) {
        selected.clear();
        selected.addAll(beforeDrag);
        for (int i = Math.min(from, to); i <= Math.max(from, to) && i < shown.size(); i++) {
            if (select) selected.add(shown.get(i).id);
            else selected.remove(shown.get(i).id);
        }
        notifyDataSetChanged();
    }

    /** Chọn hết mục đang hiện; nếu đã chọn hết rồi thì bỏ chọn. */
    void toggleAll() {
        boolean full = allSelected();
        for (Item item : shown) {
            if (full) selected.remove(item.id);
            else selected.add(item.id);
        }
        notifyDataSetChanged();
    }

    /** Chọn mọi mục đang hiện mà chưa có trong danh sách đã gửi; trả về số mục. */
    int selectUnsent(Set<String> sent) {
        selected.clear();
        for (Item item : shown)
            if (!sent.contains(item.key())) selected.add(item.id);
        notifyDataSetChanged();
        return selected.size();
    }

    boolean allSelected() {
        for (Item item : shown)
            if (!selected.contains(item.id)) return false;
        return !shown.isEmpty();
    }

    void clearSelection() {
        selected.clear();
        notifyDataSetChanged();
    }

    List<Item> selection() {
        List<Item> result = new ArrayList<>();
        for (Item item : all)
            if (selected.contains(item.id)) result.add(item);
        return result;
    }

    public int getCount() {
        return shown.size();
    }

    public Object getItem(int position) {
        return shown.get(position);
    }

    public long getItemId(int position) {
        return shown.get(position).id;
    }

    /** Ô vuông: ảnh, lớp phủ khi chọn, dấu tích, thời lượng video. */
    private static class Cell extends FrameLayout {
        final ImageView image;
        final View dim;
        final TextView check, time;

        Cell(Context context) {
            super(context);
            float dp = context.getResources().getDisplayMetrics().density;
            image = new ImageView(context);
            image.setScaleType(ImageView.ScaleType.CENTER_CROP);
            image.setBackgroundColor(context.getColor(R.color.soft));
            addView(image, new LayoutParams(-1, -1));
            dim = new View(context);
            dim.setBackgroundColor(0x66000000);
            addView(dim, new LayoutParams(-1, -1));
            check = new TextView(context);
            check.setGravity(Gravity.CENTER);
            check.setTextColor(0xFFFFFFFF);
            LayoutParams corner = new LayoutParams((int) (24 * dp), (int) (24 * dp), Gravity.TOP | Gravity.END);
            corner.setMargins(0, (int) (6 * dp), (int) (6 * dp), 0);
            addView(check, corner);
            time = new TextView(context);
            time.setTextColor(0xFFFFFFFF);
            time.setTextSize(12);
            time.setShadowLayer(4, 0, 1, 0xFF000000);
            LayoutParams bottom = new LayoutParams(-2, -2, Gravity.BOTTOM | Gravity.START);
            bottom.setMargins((int) (6 * dp), 0, 0, (int) (4 * dp));
            addView(time, bottom);
        }

        @Override
        protected void onMeasure(int width, int height) {
            super.onMeasure(width, width);
        }

        void setChecked(boolean on) {
            dim.setVisibility(on ? VISIBLE : GONE);
            GradientDrawable circle = new GradientDrawable();
            circle.setShape(GradientDrawable.OVAL);
            circle.setColor(on ? getContext().getColor(R.color.fill) : 0x44000000);
            circle.setStroke((int) (1.5f * getResources().getDisplayMetrics().density), 0xFFFFFFFF);
            check.setBackground(circle);
            check.setText(on ? "✓" : "");
        }
    }

    public View getView(int position, View reuse, ViewGroup parent) {
        Cell cell = reuse instanceof Cell ? (Cell) reuse : new Cell(context);
        Item item = shown.get(position);
        cell.setChecked(selected.contains(item.id));
        long seconds = item.duration / 1000;
        cell.time.setText(item.video ? String.format(Locale.US, "▶ %d:%02d", seconds / 60, seconds % 60) : "");

        Long id = item.id;
        if (!id.equals(cell.getTag())) {
            cell.setTag(id);
            Bitmap ready = cache.get(id);
            cell.image.setImageBitmap(ready);
            if (ready == null) {
                loader.execute(() -> {
                    // Ô đã cuộn đi chỗ khác thì khỏi tải
                    if (!id.equals(cell.getTag())) return;
                    try {
                        Bitmap thumb = context.getContentResolver().loadThumbnail(item.uri(), new Size(256, 256), null);
                        cache.put(id, thumb);
                        cell.post(() -> {
                            if (id.equals(cell.getTag())) cell.image.setImageBitmap(thumb);
                        });
                    } catch (Exception ignored) { // file hỏng hoặc vừa bị xoá
                    }
                });
            }
        }
        return cell;
    }

    void close() {
        loader.shutdownNow();
    }
}
