package vn.spduy.lanshare;

import android.view.MotionEvent;
import android.widget.GridView;

/** Giữ một ảnh rồi kéo để chọn cả dải (kéo từ ảnh đã chọn thì bỏ chọn); tới mép thì tự cuộn. */
class DragSelect implements Runnable {
    private final GridView grid;
    private final Gallery gallery;
    private final Runnable changed;
    private int anchor = -1, last;
    private boolean select;
    private float x, y;

    DragSelect(GridView grid, Gallery gallery, Runnable changed) {
        this.grid = grid;
        this.gallery = gallery;
        this.changed = changed;
        grid.setOnItemLongClickListener((parent, view, position, id) -> {
            anchor = last = position;
            select = gallery.beginDrag(position);
            x = view.getLeft() + view.getWidth() / 2f;
            y = view.getTop() + view.getHeight() / 2f;
            apply(position);
            grid.post(this);
            return true;
        });
        grid.setOnTouchListener((view, event) -> {
            if (anchor < 0) return false; // bình thường: để lưới tự cuộn và nhận chạm
            int action = event.getActionMasked();
            if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                anchor = -1;
                grid.setPressed(false);
            } else {
                x = event.getX();
                y = event.getY();
                follow();
            }
            return true;
        });
    }

    private void apply(int position) {
        gallery.dragTo(anchor, position, select);
        changed.run();
    }

    private void follow() {
        int px = (int) Math.max(1, Math.min(x, grid.getWidth() - 2));
        int py = (int) Math.max(1, Math.min(y, grid.getHeight() - 2));
        int position = grid.pointToPosition(px, py);
        // Kéo xuống khoảng trống dưới ảnh cuối cùng thì tính là ảnh cuối
        if (position < 0 && grid.getLastVisiblePosition() == gallery.getCount() - 1) {
            android.view.View end = grid.getChildAt(grid.getChildCount() - 1);
            if (end != null && py > end.getBottom()) position = gallery.getCount() - 1;
        }
        if (position >= 0 && position != last) apply(last = position);
    }

    /** Lặp mỗi khung hình khi đang kéo, cuộn nhanh dần khi ngón tay càng sát mép. */
    @Override
    public void run() {
        if (anchor < 0) return;
        float edge = grid.getHeight() * 0.15f;
        float over = y < edge ? y - edge : y > grid.getHeight() - edge ? y - (grid.getHeight() - edge) : 0;
        if (over != 0) {
            float ratio = Math.max(-1.5f, Math.min(1.5f, over / edge));
            grid.scrollListBy((int) (ratio * 18 * grid.getResources().getDisplayMetrics().density));
            follow();
        }
        grid.postOnAnimation(this);
    }
}
