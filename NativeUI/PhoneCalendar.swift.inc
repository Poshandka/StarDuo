private struct SVPhoneCalendar: View {
    @ObservedObject var model: StardewDuoModel
    @State private var selection: Int?
    @State private var showingDetail = false
    var body: some View {
        let panel = model.panel
        let today = min(27, max(0, model.number("day") - 1))
        let selected = selection ?? today
        let details = model.text("notebook.\(selected).detail").replacingOccurrences(of: "^", with: "\n")
        let cells = (0..<28).map { panel.rect("notebook.\($0)") }
        VStack(spacing: 3) {
            HStack(spacing: 5) {
                SVPixelIcon(model: model, glyph: .calendar).frame(width: 20, height: 20)
                SVText(model: model, value: "第 \(model.number("year")) 年 · \(model.season)季", height: 20)
                Spacer(minLength: 3)
                SVWorkbenchButton(model: model, title: "今日待办", height: 28) {
                    model.selectPage(StardewDuoModel.todayPage)
                }.frame(width: 82)
            }
            GeometryReader { geo in
                if panel.page == 3, let image = panel.image, cells.allSatisfy({ !$0.isEmpty }) {
                    let bounds = CGRect(x: 0, y: 0, width: image.width, height: image.height)
                    let crop = cells.reduce(CGRect.null) { $0.union($1) }.insetBy(dx: -3, dy: -3).integral.intersection(bounds)
                    if !crop.isEmpty, let grid = image.cropping(to: crop) {
                        let scale = min(geo.size.width / crop.width, geo.size.height / crop.height)
                        ZStack(alignment: .topLeading) {
                            Image(decorative: grid, scale: 1).resizable().interpolation(.none).accessibilityHidden(true)
                            ForEach(0..<28, id: \.self) { day in
                                let hit = cells[day]
                                Button { selection = day } label: {
                                    Rectangle().fill(day == selected ? svHoney.opacity(0.18) : .clear)
                                        .overlay { if day == selected { Rectangle().strokeBorder(svRed, lineWidth: max(2, 4 * scale)) } }
                                        .contentShape(Rectangle())
                                }.buttonStyle(.plain)
                                    .frame(width: hit.width * scale, height: hit.height * scale)
                                    .position(x: (hit.midX - crop.minX) * scale, y: (hit.midY - crop.minY) * scale)
                                    .accessibilityLabel("\(model.season)季 \(day + 1) 日" + (day == today ? "，今天" : ""))
                                    .accessibilityIdentifier("StarDuoCalendarDay.\(day + 1)")
                                    .accessibilityAddTraits(day == selected ? .isSelected : [])
                            }
                        }.frame(width: crop.width * scale, height: crop.height * scale)
                            .frame(maxWidth: .infinity, maxHeight: .infinity)
                    }
                } else {
                    SVText(model: model, value: "正在读取日历", height: 20)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
            Button { showingDetail = true } label: {
                HStack(spacing: 8) {
                    SVText(model: model, value: "\(model.season)季 \(selected + 1) 日", height: 18)
                    Text(verbatim: details.isEmpty ? "没有安排" : details)
                        .font(.system(size: 15)).lineLimit(1)
                    Spacer(minLength: 0)
                }.padding(.horizontal, 9).frame(minHeight: 31)
                    .background(SVBox(model: model, edge: 5, fill: svCream))
            }.buttonStyle(.plain)
                .popover(isPresented: $showingDetail) {
                    ScrollView { Text(verbatim: details.isEmpty ? "没有安排" : details).padding(14) }
                        .frame(idealWidth: 260, idealHeight: 100).presentationCompactAdaptation(.popover)
                }
        }.padding(7).background(SVBox(model: model, edge: 8, dialoguePaper: true))
    }
}
