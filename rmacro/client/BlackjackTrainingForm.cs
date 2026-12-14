using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RMacro
{
    // Explicitly labelled samples only. The persisted data consists of the
    // three tiny grayscale rank areas, not a screenshot or a game capture.
    internal sealed class BlackjackTrainingForm : Form
    {
        private readonly BlackjackRankLibrary source;
        private readonly Func<bool> authorized;
        private readonly byte[][] glyphs;
        private readonly ComboBox[] ranks = new ComboBox[3];
        private readonly List<Image> previews = new List<Image>();
        private readonly CheckBox confirmed;
        internal BlackjackRankLibrary TrainedLibrary;

        internal BlackjackTrainingForm(BlackjackRankLibrary library, byte[][] values, DateTime capturedAt, Func<bool> authorized)
        {
            if (library == null || values == null || values.Length != 3 || authorized == null) throw new ArgumentException("Нет образца для обучения.");
            source = library; this.authorized = authorized; glyphs = values;
            Text = "Обучение распознаванию карт"; StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(548, 405); MinimumSize = new Size(564, 444);
            Font = new Font("Segoe UI", 10F); BackColor = Color.FromArgb(23, 25, 30); ForeColor = Color.White;
            AddLabel("Кадр от " + capturedAt.ToLocalTime().ToString("HH:mm:ss") + ". Он может уже устареть!", 16, 12, 520, 26);
            AddLabel("Укажите номиналы только там, где вы точно их видите.", 16, 39, 520, 27);
            string[] names = { "Дилер", "Ваша первая", "Ваша вторая" };
            for (int i = 0; i < 3; i++)
            {
                int x = 16 + i * 176;
                AddLabel(names[i], x, 74, 165, 24);
                PictureBox picture = new PictureBox(); picture.SetBounds(x, 100, 156, 126);
                picture.BackColor = Color.White; picture.SizeMode = PictureBoxSizeMode.Normal;
                Bitmap preview = Preview(glyphs[i]); previews.Add(preview); picture.Image = preview; Controls.Add(picture);
                ComboBox rank = new ComboBox(); rank.Name = "trainingRank" + i;
                rank.DropDownStyle = ComboBoxStyle.DropDownList; rank.SetBounds(x, 234, 156, 28);
                rank.Items.Add("Не обучать"); rank.Items.AddRange(BlackjackRankLibrary.Ranks); rank.SelectedIndex = 0;
                ranks[i] = rank; Controls.Add(rank);
            }
            confirmed = new CheckBox(); confirmed.Name = "trainingConfirmed";
            confirmed.Text = "Я проверил выбранные номиналы на изображениях";
            confirmed.SetBounds(16, 272, 520, 28); Controls.Add(confirmed);
            AddLabel("Сохраняются только маленькие чёрно-белые образцы цифр.\nОни не отправляются и не являются полным скриншотом.", 16, 307, 520, 45);
            Button save = new Button(); save.Name = "trainingSave"; save.Text = "Сохранить образцы"; save.ForeColor = Color.Black;
            save.SetBounds(16, 356, 210, 32); save.Click += SaveSamples; Controls.Add(save);
            Button cancel = new Button(); cancel.Text = "Отмена"; cancel.ForeColor = Color.Black; cancel.SetBounds(236, 356, 130, 32);
            cancel.DialogResult = DialogResult.Cancel; Controls.Add(cancel); CancelButton = cancel;
        }
        private void AddLabel(string text, int x, int y, int width, int height)
        { Label label = new Label(); label.Text = text; label.SetBounds(x, y, width, height); Controls.Add(label); }
        private static Bitmap Preview(byte[] glyph)
        {
            if (glyph == null || glyph.Length != BlackjackRankLibrary.SampleSize) throw new ArgumentException("Неверное изображение номинала.");
            const int scale = 6;
            Bitmap image = new Bitmap(BlackjackRankLibrary.Width * scale, BlackjackRankLibrary.Height * scale);
            for (int y = 0; y < BlackjackRankLibrary.Height; y++)
                for (int x = 0; x < BlackjackRankLibrary.Width; x++)
                {
                    int value = glyph[y * BlackjackRankLibrary.Width + x]; Color color = Color.FromArgb(value, value, value);
                    for (int dy = 0; dy < scale; dy++) for (int dx = 0; dx < scale; dx++) image.SetPixel(x * scale + dx, y * scale + dy, color);
                }
            return image;
        }
        private void SaveSamples(object sender, EventArgs args)
        {
            if (!authorized()) { MessageBox.Show(this, "Доступ завершён."); return; }
            if (!confirmed.Checked) { MessageBox.Show(this, "Сначала подтвердите проверку номиналов."); return; }
            try
            {
                BlackjackRankLibrary next = source.Clone(); int added = 0;
                for (int i = 0; i < ranks.Length; i++)
                    if (ranks[i].SelectedIndex > 0) { next.Add((string)ranks[i].SelectedItem, glyphs[i]); added++; }
                if (added == 0) { MessageBox.Show(this, "Выберите хотя бы один номинал."); return; }
                if (!authorized()) return;
                next.Save(); TrainedLibrary = next; DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex) { MessageBox.Show(this, "Образцы не сохранены: " + ex.Message); }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) foreach (Image image in previews) image.Dispose();
            base.Dispose(disposing);
        }
    }
}
