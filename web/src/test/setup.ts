import { configure } from '@testing-library/react'

// Pages behind lazy routes (the chart library) are compiled on first import. With every test file running in
// parallel that alone can pass Testing Library's default 1 s wait, which made page tests fail at random.
configure({ asyncUtilTimeout: 5000 })
