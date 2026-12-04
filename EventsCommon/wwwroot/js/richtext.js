// Editor di testo ricco (Quill 1.3.7 da cdnjs, caricato solo quando serve).
window.eventsRichText = {
    editors: {},
    loading: null,
    load() {
        if (window.Quill) {
            return Promise.resolve();
        }
        if (!this.loading) {
            this.loading = new Promise((resolve, reject) => {
                const css = document.createElement("link");
                css.rel = "stylesheet";
                css.href = "https://cdnjs.cloudflare.com/ajax/libs/quill/1.3.7/quill.snow.min.css";
                document.head.appendChild(css);
                const script = document.createElement("script");
                script.src = "https://cdnjs.cloudflare.com/ajax/libs/quill/1.3.7/quill.min.js";
                script.onload = () => resolve();
                script.onerror = () => { this.loading = null; reject(new Error("Quill non disponibile")); };
                document.head.appendChild(script);
            });
        }
        return this.loading;
    },
    // Colours and alignment are written as inline styles, the only ones mail programs understand.
    mailReady: false,
    prepareMail() {
        if (!this.mailReady) {
            Quill.register(Quill.import("attributors/style/align"), true);
            this.mailReady = true;
        }
    },
    async initMail(id, imageInputId) {
        await this.load();
        const host = document.getElementById(id);
        if (!host) {
            return;
        }
        this.prepareMail();
        host.innerHTML = "";
        const surface = document.createElement("div");
        host.appendChild(surface);
        this.editors[id] = new Quill(surface, {
            theme: "snow",
            modules: {
                toolbar: {
                    container: [
                        [{ header: [2, 3, false] }],
                        ["bold", "italic", "underline", "strike"],
                        [{ color: [] }, { background: [] }],
                        [{ align: [] }],
                        [{ list: "ordered" }, { list: "bullet" }],
                        ["link", "image", "blockquote"],
                        ["clean"]
                    ],
                    // The picture is uploaded to the site instead of being embedded in the text.
                    handlers: { image: () => document.getElementById(imageInputId)?.click() }
                }
            }
        });
    },
    setHtml(id, html) {
        const quill = this.editors[id];
        if (!quill) {
            return;
        }
        quill.setContents([]);
        if (html) {
            quill.clipboard.dangerouslyPasteHTML(html);
        }
    },
    insertImage(id, url) {
        const quill = this.editors[id];
        if (!quill) {
            return;
        }
        const index = quill.getSelection(true).index;
        quill.insertEmbed(index, "image", url, "user");
        quill.setSelection(index + 1);
    },
    async init(id, html) {
        await this.load();
        const host = document.getElementById(id);
        if (!host) {
            return;
        }
        host.innerHTML = "";
        const surface = document.createElement("div");
        host.appendChild(surface);
        const quill = new Quill(surface, {
            theme: "snow",
            modules: {
                toolbar: [
                    [{ header: [2, 3, false] }],
                    ["bold", "italic", "underline"],
                    [{ list: "ordered" }, { list: "bullet" }],
                    ["link", "blockquote"],
                    ["clean"]
                ]
            }
        });
        if (html) {
            quill.clipboard.dangerouslyPasteHTML(html);
        }
        this.editors[id] = quill;
    },
    getHtml(id) {
        const quill = this.editors[id];
        if (!quill) {
            return "";
        }
        return quill.getText().trim().length === 0 && !quill.root.querySelector("img") ? "" : quill.root.innerHTML;
    }
};
